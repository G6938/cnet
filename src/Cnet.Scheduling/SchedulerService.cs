using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Cnet.Scheduling;

/// <summary>
/// One hosted service for every registered job. Each tick it starts whatever is due, on its own task,
/// so a slow job never delays another; a job still running from a previous tick is skipped instead of
/// being started a second time; a slot that passed while the process was down is handled by the
/// configured <see cref="JobMisfirePolicy"/>; and stopping the host waits for running jobs before it
/// cancels them.
/// </summary>
public sealed partial class SchedulerService : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IScheduledJobLock _lock;
    private readonly ILogger<SchedulerService> _logger;
    private readonly TimeProvider _time;
    private readonly CnetSchedulingOptions _options;
    private readonly Dictionary<JobRegistration, JobState> _states = [];
    private readonly List<Task> _running = [];
    private readonly CancellationTokenSource _stopping = new();
    private readonly Lock _gate = new();
    private bool _shutdownStarted;

    public SchedulerService(
        IServiceScopeFactory scopes,
        IEnumerable<JobRegistration> registrations,
        IOptions<CnetSchedulingOptions> options,
        ILogger<SchedulerService> logger,
        TimeProvider? time = null,
        IScheduledJobLock? jobLock = null)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        ArgumentNullException.ThrowIfNull(registrations);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        _scopes = scopes;
        _logger = logger;
        _options = options.Value;
        _time = time ?? TimeProvider.System;
        _lock = jobLock ?? new InProcessJobLock();

        var now = _time.GetUtcNow();
        foreach (var registration in registrations)
        {
            _states[registration] = new JobState(
                registration.RunOnStart ? now : registration.Schedule.NextOccurrence(now));
        }
    }

    /// <summary>The jobs this scheduler owns, in registration order. Useful for diagnostics.</summary>
    public IReadOnlyCollection<JobRegistration> Jobs => _states.Keys;

    /// <summary>True while at least one job is running.</summary>
    public bool HasRunningJobs
    {
        get
        {
            lock (_gate)
            {
                return _running.Count > 0;
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.SchedulerStarted(Jobs.Count, _options.TickInterval);

        // Job tokens are cancelled through _stopping, so StopAsync can order "wait, then cancel".
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, _stopping.Token);

        while (!linked.IsCancellationRequested)
        {
            Tick(linked.Token);

            try
            {
                await Task.Delay(_options.TickInterval, _time, linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>Waits for running jobs, then cancels whatever is left when the budget is gone.</summary>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        Task[] pending;
        lock (_gate)
        {
            _shutdownStarted = true;
            pending = [.. _running];
        }
        if (pending.Length > 0)
        {
            _logger.ShutdownWaiting(pending.Length, _options.ShutdownTimeout);

            try
            {
                await Task.WhenAll(pending)
                    .WaitAsync(_options.ShutdownTimeout, _time, cancellationToken)
                    .ConfigureAwait(false);
                _logger.ShutdownCompleted();
            }
            catch (TimeoutException)
            {
                _logger.ShutdownCancelling(_options.ShutdownTimeout);
            }
            catch (OperationCanceledException)
            {
                _logger.ShutdownCancelling(_options.ShutdownTimeout);
            }
        }

        await _stopping.CancelAsync().ConfigureAwait(false);
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Runs every due job once. Exposed so a test, or a host without a clock loop, can drive it.</summary>
    public void Tick(CancellationToken cancellationToken = default)
    {
        var now = _time.GetUtcNow();
        List<(JobRegistration Registration, DateTimeOffset Due, bool CatchUp, TaskCompletionSource Completion)> due;

        lock (_gate)
        {
            if (_shutdownStarted)
            {
                return;
            }

            _running.RemoveAll(task => task.IsCompleted);
            due = [];

            foreach (var (registration, state) in _states)
            {
                if (Volatile.Read(ref state.Running) != 0)
                {
                    continue;
                }

                var owed = state.Pending > 0;
                if (!owed && state.NextDue > now)
                {
                    continue;
                }

                if (!owed && now - state.NextDue >= _options.MisfireThreshold)
                {
                    // The slot passed while nothing was running: the policy decides what it is worth.
                    if (_options.MisfirePolicy == JobMisfirePolicy.Skip)
                    {
                        state.NextDue = registration.Schedule.NextOccurrence(now);
                        state.Missed++;
                        _logger.MisfiredSkipped(registration.Name, state.Missed);
                        continue;
                    }

                    if (_options.MisfirePolicy == JobMisfirePolicy.CatchUp)
                    {
                        var slots = MissedSlots(registration, state.NextDue, now);
                        state.Pending = Math.Min(slots, _options.MaxCatchUpRuns);
                        _logger.MisfiredCatchingUp(registration.Name, state.Missed + 1, state.Pending, slots);
                    }
                    else
                    {
                        state.Pending = 1;
                        _logger.MisfiredRunningOnce(registration.Name, state.Missed + 1);
                    }

                    state.NextDue = registration.Schedule.NextOccurrence(now);
                    state.Missed++;
                    owed = true;
                }

                var catchUp = owed;
                if (catchUp)
                {
                    state.Pending--;
                }

                Volatile.Write(ref state.Running, 1);
                var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _running.Add(completion.Task);
                due.Add((registration, state.NextDue, catchUp, completion));
            }
        }

        foreach (var (registration, servedDue, catchUp, completion) in due)
        {
            _ = RunTrackedAsync(registration, servedDue, catchUp, completion, cancellationToken);
        }
    }

    private async Task RunTrackedAsync(JobRegistration registration, DateTimeOffset due, bool catchUp,
        TaskCompletionSource completion, CancellationToken cancellationToken)
    {
        try
        {
            await RunAsync(registration, due, catchUp, cancellationToken).ConfigureAwait(false);
            completion.TrySetResult();
        }
        catch (Exception exception)
        {
            completion.TrySetException(exception);
        }
    }

    private static int MissedSlots(JobRegistration registration, DateTimeOffset from, DateTimeOffset now)
    {
        if (registration.Schedule.Interval is not { } interval || interval <= TimeSpan.Zero)
        {
            return 1;
        }

        return (int)Math.Min(int.MaxValue, (now - from).Ticks / interval.Ticks);
    }

    private async Task RunAsync(JobRegistration registration, DateTimeOffset due, bool catchUp, CancellationToken stoppingToken)
    {
        var state = _states[registration];
        var name = registration.Name;
        IAsyncDisposable? held = null;

        try
        {
            held = await _lock.TryAcquireAsync(name, due, stoppingToken).ConfigureAwait(false);
            if (held is null)
            {
                _logger.SlotOwnedElsewhere(name);
                return;
            }

            // The timeout is measured by the monotonic clock inside CancelAfter, so a wall-clock jump
            // cannot end a run early or keep it alive.
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            budget.CancelAfter(_options.JobTimeout);

            await using var scope = _scopes.CreateAsyncScope();
            var job = (IScheduledJob)scope.ServiceProvider.GetRequiredService(registration.JobType);

            _logger.JobStarting(name, due);
            await job.RunAsync(budget.Token).ConfigureAwait(false);

            Interlocked.Increment(ref state.Runs);
            _logger.JobFinished(name);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            _logger.JobCancelledByShutdown(name);
        }
        catch (OperationCanceledException)
        {
            Interlocked.Increment(ref state.Failures);
            _logger.JobTimedOut(name, _options.JobTimeout);
        }
        catch (Exception exception)
        {
            Interlocked.Increment(ref state.Failures);
            _logger.JobFailed(exception, name);
        }
        finally
        {
            if (held is not null)
            {
                await held.DisposeAsync().ConfigureAwait(false);
            }

            // Fixed-delay schedules count from the end of the run; fixed-rate ones keep their rhythm. A
            // catch-up run is paying for a slot that is already accounted for, so it moves nothing.
            if (!catchUp)
            {
                state.NextDue = registration.Schedule.NextAfterRun(due, _time.GetUtcNow());
            }

            Volatile.Write(ref state.Running, 0);
        }
    }



    /// <summary>How many times a job has run, how many of those failed, and how many slots it missed.</summary>
    public (int Runs, int Failures, int Missed) Statistics(JobRegistration registration)
    {
        var state = _states[registration];
        return (Volatile.Read(ref state.Runs), Volatile.Read(ref state.Failures), Volatile.Read(ref state.Missed));
    }
}

internal static partial class SchedulerLogs
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "cnet scheduler started with {JobCount} job(s), tick {Tick}")]
    internal static partial void SchedulerStarted(this ILogger logger, int jobCount, TimeSpan tick);

    [LoggerMessage(EventId = 2, Level = LogLevel.Debug, Message = "cnet job {Job} starting its run due at {Due}")]
    internal static partial void JobStarting(this ILogger logger, string job, DateTimeOffset due);

    [LoggerMessage(EventId = 3, Level = LogLevel.Debug, Message = "cnet job {Job} finished")]
    internal static partial void JobFinished(this ILogger logger, string job);

    [LoggerMessage(EventId = 4, Level = LogLevel.Information, Message = "cnet job {Job} cancelled because the host is stopping")]
    internal static partial void JobCancelledByShutdown(this ILogger logger, string job);

    [LoggerMessage(EventId = 5, Level = LogLevel.Error, Message = "cnet job {Job} was cancelled after its {Timeout} budget")]
    internal static partial void JobTimedOut(this ILogger logger, string job, TimeSpan timeout);

    [LoggerMessage(EventId = 6, Level = LogLevel.Error, Message = "cnet job {Job} failed; the next run keeps its schedule")]
    internal static partial void JobFailed(this ILogger logger, Exception exception, string job);

    [LoggerMessage(EventId = 7, Level = LogLevel.Warning, Message = "cnet job {Job} missed {missedSlots} slot(s); skipping to the next one")]
    internal static partial void MisfiredSkipped(this ILogger logger, string job, int missedSlots);

    [LoggerMessage(EventId = 8, Level = LogLevel.Warning, Message = "cnet job {Job} missed {missedSlots} slot(s); running once now")]
    internal static partial void MisfiredRunningOnce(this ILogger logger, string job, int missedSlots);

    [LoggerMessage(EventId = 9, Level = LogLevel.Warning, Message = "cnet job {Job} missed {missedSlots} slot(s); catching up {catchUp} run(s) of {scheduled}")]
    internal static partial void MisfiredCatchingUp(this ILogger logger, string job, int missedSlots, int catchUp, int scheduled);

    [LoggerMessage(EventId = 10, Level = LogLevel.Information, Message = "cnet job {Job} skipped: another instance owns this slot")]
    internal static partial void SlotOwnedElsewhere(this ILogger logger, string job);

    [LoggerMessage(EventId = 11, Level = LogLevel.Information, Message = "cnet scheduler stopping: waiting up to {Timeout} for {RunningJobs} running job(s)")]
    internal static partial void ShutdownWaiting(this ILogger logger, int runningJobs, TimeSpan timeout);

    [LoggerMessage(EventId = 12, Level = LogLevel.Information, Message = "cnet scheduler stopped cleanly; every running job finished")]
    internal static partial void ShutdownCompleted(this ILogger logger);

    [LoggerMessage(EventId = 13, Level = LogLevel.Warning, Message = "cnet scheduler cancelling jobs still running after {Timeout}")]
    internal static partial void ShutdownCancelling(this ILogger logger, TimeSpan timeout);
}
