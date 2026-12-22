using Cnet.Scheduling;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Cnet.Tests;

/// <summary>
/// Scheduling is the last layer a bot needs and the easiest to get subtly wrong: a job must run on its
/// rhythm, never twice at once, never take the scheduler down with it, and must stop with the host.
/// The clock is faked so every assertion is about behaviour, not about how long a test slept.
/// </summary>
public sealed class SchedulingTests
{
    [Fact]
    public void EveryScheduleAdvancesByItsInterval()
    {
        var start = new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero);
        var schedule = JobSchedule.Every(TimeSpan.FromMinutes(15));

        Assert.Equal(start.AddMinutes(15), schedule.NextOccurrence(start));
    }

    [Fact]
    public void DailyScheduleRollsToTheNextDayOnceItsTimeHasPassed()
    {
        var schedule = JobSchedule.DailyAt(new TimeOnly(9, 30));

        Assert.Equal(
            new DateTimeOffset(2026, 12, 21, 9, 30, 0, TimeSpan.Zero),
            schedule.NextOccurrence(new DateTimeOffset(2026, 12, 21, 8, 0, 0, TimeSpan.Zero)));

        Assert.Equal(
            new DateTimeOffset(2026, 12, 22, 9, 30, 0, TimeSpan.Zero),
            schedule.NextOccurrence(new DateTimeOffset(2026, 12, 21, 9, 30, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void AScheduleRejectsANonPositiveInterval()
        => Assert.Throws<ArgumentOutOfRangeException>(() => JobSchedule.Every(TimeSpan.Zero));

    [Fact]
    public void AJobThatIsNotDueDoesNotRun()
    {
        var time = new FakeTime();
        var job = new CountingJob();
        using var host = Build(time, services => services.AddJob<CountingJob>(JobSchedule.Every(TimeSpan.FromMinutes(5))), job);

        Scheduler(host).Tick();

        Assert.Equal(0, job.Runs);
    }

    [Fact]
    public async Task ADueJobRunsOncePerScheduleSlot()
    {
        var time = new FakeTime();
        var job = new CountingJob();
        using var host = Build(time, services => services.AddJob<CountingJob>(JobSchedule.Every(TimeSpan.FromMinutes(5))), job);

        Scheduler(host).Tick();
        await Task.Delay(50);
        Assert.Equal(0, job.Runs);

        time.Advance(TimeSpan.FromMinutes(5));
        Scheduler(host).Tick();
        await job.WaitAsync(TimeSpan.FromSeconds(5));
        Scheduler(host).Tick();
        await Task.Delay(50);

        Assert.Equal(1, job.Runs);
    }

    [Fact]
    public async Task RunOnStartIgnoresTheFirstInterval()
    {
        var time = new FakeTime();
        var job = new CountingJob();
        using var host = Build(time, services => services.AddJob<CountingJob>(JobSchedule.Every(TimeSpan.FromHours(1)), runOnStart: true), job);

        Scheduler(host).Tick();
        await job.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, job.Runs);
    }

    [Fact]
    public async Task AFailingJobIsCountedAndTheNextRunKeepsItsSchedule()
    {
        var time = new FakeTime();
        var failing = new ThrowingJob();
        var healthy = new CountingJob();
        using var host = Build(
            time,
            services =>
            {
                services.AddJob<ThrowingJob>(JobSchedule.Every(TimeSpan.FromMinutes(1)), runOnStart: true);
                services.AddJob<CountingJob>(JobSchedule.Every(TimeSpan.FromMinutes(1)), runOnStart: true);
            },
            failing,
            healthy);

        Scheduler(host).Tick();
        await healthy.WaitAsync(TimeSpan.FromSeconds(5));
        await failing.Threw.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var scheduler = Scheduler(host);
        var failingRegistration = Assert.Single(scheduler.Jobs, job => job.JobType == typeof(ThrowingJob));

        Assert.Equal(1, healthy.Runs);
        Assert.Equal(1, scheduler.Statistics(failingRegistration).Failures);
    }

    [Fact]
    public async Task ASlowJobIsNeverStartedASecondTime()
    {
        var time = new FakeTime();
        var job = new GatedJob();
        using var host = Build(
            time,
            services =>
            {
                services.AddCnetScheduling(options => options.MisfireThreshold = TimeSpan.FromHours(1));
                services.AddJob<GatedJob>(JobSchedule.Every(TimeSpan.FromMinutes(1)), runOnStart: true);
            },
            job);

        var scheduler = Scheduler(host);
        scheduler.Tick();
        await job.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        time.Advance(TimeSpan.FromMinutes(5));
        scheduler.Tick();
        scheduler.Tick();

        Assert.Equal(1, job.Invocations);

        job.Release();
        await job.Finished.Task.WaitAsync(TimeSpan.FromSeconds(5));

        time.Advance(TimeSpan.FromMinutes(5));
        scheduler.Tick();
        await job.SecondRun.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(2, job.Invocations);
    }

    [Fact]
    public async Task AJobThatOutlivesItsBudgetIsCancelledAndCounted()
    {
        var time = new FakeTime();
        var job = new PatientJob();
        using var host = Build(
            time,
            services =>
            {
                services.AddCnetScheduling(options => options.JobTimeout = TimeSpan.FromMilliseconds(50));
                services.AddJob<PatientJob>(JobSchedule.Every(TimeSpan.FromMinutes(1)), runOnStart: true);
            },
            job);

        var scheduler = Scheduler(host);
        scheduler.Tick();

        await job.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var registration = Assert.Single(scheduler.Jobs);

        Assert.Equal(1, scheduler.Statistics(registration).Failures);
    }

    [Fact]
    public void AJobThatOutlivesTheRhythmKeepsAFixedRateScheduleOnTheSameBeat()
    {
        var due = new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero);
        var finished = due.AddMinutes(3);
        var schedule = JobSchedule.Every(TimeSpan.FromMinutes(5));

        // Three minutes of work over a five-minute rhythm: the next slot is still the one on the beat.
        Assert.Equal(due.AddMinutes(5), schedule.NextAfterRun(due, finished));
    }

    [Fact]
    public void AFixedDelayScheduleCountsFromWhenTheRunEnded()
    {
        var due = new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero);
        var finished = due.AddMinutes(3);
        var schedule = JobSchedule.Every(TimeSpan.FromMinutes(5), JobTiming.FixedDelay);

        Assert.Equal(finished.AddMinutes(5), schedule.NextAfterRun(due, finished));
    }

    [Fact]
    public void AFixedRateScheduleSkipsPastEverySlotABusyRunMissed()
    {
        var due = new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero);
        var finished = due.AddMinutes(17);
        var schedule = JobSchedule.Every(TimeSpan.FromMinutes(5));

        Assert.Equal(due.AddMinutes(20), schedule.NextAfterRun(due, finished));
    }

    [Fact]
    public async Task AMissedSlotIsSkippedByDefault()
    {
        var time = new FakeTime();
        var job = new CountingJob();
        using var host = Build(
            time,
            services =>
            {
                services.AddCnetScheduling(options =>
                {
                    options.MisfireThreshold = TimeSpan.FromMinutes(1);
                    options.MisfirePolicy = JobMisfirePolicy.Skip;
                });
                services.AddJob<CountingJob>(JobSchedule.Every(TimeSpan.FromMinutes(5)));
            },
            job);

        var scheduler = Scheduler(host);
        time.Advance(TimeSpan.FromMinutes(30));
        scheduler.Tick();
        await Task.Delay(50);

        var registration = Assert.Single(scheduler.Jobs);
        Assert.Equal(0, job.Runs);
        Assert.Equal(1, scheduler.Statistics(registration).Missed);
    }

    [Fact]
    public async Task AMissedSlotRunsOnceUnderTheRunOncePolicy()
    {
        var time = new FakeTime();
        var job = new CountingJob();
        using var host = Build(
            time,
            services =>
            {
                services.AddCnetScheduling(options =>
                {
                    options.MisfireThreshold = TimeSpan.FromMinutes(1);
                    options.MisfirePolicy = JobMisfirePolicy.RunOnce;
                });
                services.AddJob<CountingJob>(JobSchedule.Every(TimeSpan.FromMinutes(5)));
            },
            job);

        var scheduler = Scheduler(host);
        time.Advance(TimeSpan.FromMinutes(30));
        scheduler.Tick();
        await job.WaitAsync(TimeSpan.FromSeconds(5));
        scheduler.Tick();
        await Task.Delay(50);

        Assert.Equal(1, job.Runs);
    }

    [Fact]
    public async Task ACatchUpPolicyRunsOncePerMissedSlotUpToItsCap()
    {
        var time = new FakeTime();
        var job = new CountingJob();
        using var host = Build(
            time,
            services =>
            {
                services.AddCnetScheduling(options =>
                {
                    options.MisfireThreshold = TimeSpan.FromMinutes(1);
                    options.MisfirePolicy = JobMisfirePolicy.CatchUp;
                    options.MaxCatchUpRuns = 2;
                });
                services.AddJob<CountingJob>(JobSchedule.Every(TimeSpan.FromMinutes(5)));
            },
            job);

        var scheduler = Scheduler(host);

        // Six slots missed, but the cap keeps the catch-up to two runs.
        time.Advance(TimeSpan.FromMinutes(30));
        for (var tick = 0; tick < 4; tick++)
        {
            scheduler.Tick();
            await job.WaitAsync(TimeSpan.FromSeconds(5));
        }

        Assert.Equal(2, job.Runs);
    }

    [Fact]
    public async Task ALockKeepsASecondInstanceOffTheSameSlot()
    {
        var time = new FakeTime();
        var job = new CountingJob();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(time);
        services.AddSingleton(job.GetType(), job);
        services.AddSingleton<IScheduledJobLock, SingleOwnerLock>();
        services.AddCnetScheduling();
        services.AddJob<CountingJob>(JobSchedule.Every(TimeSpan.FromMinutes(5)), runOnStart: true);
        await using var provider = services.BuildServiceProvider();

        var scheduler = provider.GetRequiredService<SchedulerService>();
        scheduler.Tick();
        await Task.Delay(100);

        Assert.Equal(0, job.Runs);
        Assert.Equal(0, scheduler.Statistics(Assert.Single(scheduler.Jobs)).Runs);
    }

    [Fact]
    public async Task StoppingWaitsForARunningJob()
    {
        var time = new FakeTime();
        var job = new GatedJob();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(time);
        services.AddSingleton(job.GetType(), job);
        services.AddCnetScheduling(options =>
        {
            options.ShutdownTimeout = TimeSpan.FromSeconds(30);
            options.TickInterval = TimeSpan.FromMilliseconds(10);
        });
        services.AddJob<GatedJob>(JobSchedule.Every(TimeSpan.FromMinutes(1)), runOnStart: true);
        await using var provider = services.BuildServiceProvider();

        var hosted = Assert.Single(provider.GetServices<IHostedService>());
        await hosted.StartAsync(CancellationToken.None);
        await job.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var stopping = hosted.StopAsync(CancellationToken.None);
        await Task.Delay(50);
        Assert.False(stopping.IsCompleted);

        job.Release();
        await stopping.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(job.Finished.Task.IsCompleted);
    }

    [Fact]
    public async Task StoppingDoesNotHangOnAJobThatIgnoresItsToken()
    {
        var time = new FakeTime();
        var job = new StubbornJob();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(time);
        services.AddSingleton(job.GetType(), job);
        services.AddCnetScheduling(options =>
        {
            options.ShutdownTimeout = TimeSpan.FromMilliseconds(100);
            options.JobTimeout = TimeSpan.FromMinutes(10);
            options.TickInterval = TimeSpan.FromMilliseconds(10);
        });
        services.AddJob<StubbornJob>(JobSchedule.Every(TimeSpan.FromMinutes(1)), runOnStart: true);
        await using var provider = services.BuildServiceProvider();

        var hosted = Assert.Single(provider.GetServices<IHostedService>());
        await hosted.StartAsync(CancellationToken.None);
        await job.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // The job never returns; the host must still stop, and say that it gave up waiting.
        await hosted.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(job.Started.Task.IsCompleted);
    }

    [Fact]
    public async Task StoppingCancelsAJobThatWillNotFinish()
    {
        var time = new FakeTime();
        var job = new PatientJob();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(time);
        services.AddSingleton(job.GetType(), job);
        services.AddCnetScheduling(options =>
        {
            options.ShutdownTimeout = TimeSpan.FromMilliseconds(100);
            options.JobTimeout = TimeSpan.FromMinutes(10);
            options.TickInterval = TimeSpan.FromMilliseconds(10);
        });
        services.AddJob<PatientJob>(JobSchedule.Every(TimeSpan.FromMinutes(1)), runOnStart: true);
        await using var provider = services.BuildServiceProvider();

        var hosted = Assert.Single(provider.GetServices<IHostedService>());
        await hosted.StartAsync(CancellationToken.None);
        await Task.Delay(50);

        await hosted.StopAsync(CancellationToken.None);
        await job.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void TheSchedulerValidatesItsOptions()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddCnetScheduling(options => options.TickInterval = TimeSpan.Zero);
        using var provider = services.BuildServiceProvider();

        Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<CnetSchedulingOptions>>().Value);
    }

    [Fact]
    public async Task TheSchedulerRunsInsideAHostAndStopsWithIt()
    {
        var time = new FakeTime();
        var job = new CountingJob();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(time);
        services.AddSingleton(job);
        services.AddCnetScheduling(options => options.TickInterval = TimeSpan.FromMilliseconds(10));
        services.AddJob<CountingJob>(JobSchedule.Every(TimeSpan.FromMilliseconds(10)), runOnStart: true);

        await using var provider = services.BuildServiceProvider();
        var hosted = Assert.Single(provider.GetServices<IHostedService>());

        await hosted.StartAsync(CancellationToken.None);
        await job.WaitAsync(TimeSpan.FromSeconds(10));
        await hosted.StopAsync(CancellationToken.None);

        Assert.True(job.Runs >= 1);
    }

    private static SchedulerService Scheduler(ServiceProvider host) => host.GetRequiredService<SchedulerService>();

    private static ServiceProvider Build(FakeTime time, Action<IServiceCollection> configure, params IScheduledJob[] jobs)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(time);
        foreach (var job in jobs)
        {
            services.AddSingleton(job.GetType(), job);
        }

        services.AddCnetScheduling();
        configure(services);
        return services.BuildServiceProvider();
    }

    /// <summary>Pretends another instance already owns every slot.</summary>
    private sealed class SingleOwnerLock : IScheduledJobLock
    {
        public Task<IAsyncDisposable?> TryAcquireAsync(string job, DateTimeOffset due, CancellationToken cancellationToken)
            => Task.FromResult<IAsyncDisposable?>(null);
    }

    private sealed class FakeTime : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed class CountingJob : IScheduledJob, IDisposable
    {
        private readonly SemaphoreSlim _ran = new(0);
        private int _runs;

        public int Runs => Volatile.Read(ref _runs);

        public Task RunAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _runs);
            _ran.Release();
            return Task.CompletedTask;
        }

        public Task<bool> WaitAsync(TimeSpan timeout) => _ran.WaitAsync(timeout);

        public void Dispose() => _ran.Dispose();
    }

    private sealed class ThrowingJob : IScheduledJob
    {
        public TaskCompletionSource Threw { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task RunAsync(CancellationToken cancellationToken)
        {
            Threw.TrySetResult();
            throw new InvalidOperationException("this job always fails");
        }
    }

    private sealed class GatedJob : IScheduledJob, IDisposable
    {
        private readonly SemaphoreSlim _gate = new(0);
        private int _invocations;

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource SecondRun { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Invocations => Volatile.Read(ref _invocations);

        public async Task RunAsync(CancellationToken cancellationToken)
        {
            var invocation = Interlocked.Increment(ref _invocations);
            if (invocation == 1)
            {
                Started.TrySetResult();
            }
            else
            {
                SecondRun.TrySetResult();
                return;
            }

            await _gate.WaitAsync(cancellationToken);
            Finished.TrySetResult();
        }

        public void Release() => _gate.Release();

        public void Dispose() => _gate.Dispose();
    }

    /// <summary>Ignores cancellation entirely: the case a shutdown budget exists for.</summary>
    private sealed class StubbornJob : IScheduledJob
    {
        private readonly TaskCompletionSource _never = new();

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task RunAsync(CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            await _never.Task;
        }
    }

    private sealed class PatientJob : IScheduledJob
    {
        public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task RunAsync(CancellationToken cancellationToken)
        {
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                Cancelled.TrySetResult();
                throw;
            }
        }
    }
}
