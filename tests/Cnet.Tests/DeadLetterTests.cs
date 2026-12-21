using System.Collections.Concurrent;
using System.Threading.Channels;
using Cnet.DependencyInjection;
using Cnet.Pipeline;
using Cnet.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;

namespace Cnet.Tests;

/// <summary>
/// A queue redelivers an update whose lease was never acknowledged, so with redelivery on and no
/// attempt cap one permanently failing update is handed to the worker forever. These tests pin the
/// cap and the dead-letter sink that ends it.
/// </summary>
public sealed class DeadLetterTests
{
    [Fact]
    public async Task AFailingUpdateIsDeadLetteredWhenTheAttemptCapIsReached()
    {
        using var run = await FailingRun.StartAsync(retryFailedLeases: true, maxAttempts: 2);

        var letter = await run.Sink!.Received.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, letter.Update.Id);
        Assert.Equal(2, letter.Attempts);

        var started = Environment.TickCount64;
        while (run.Channel.Completed == 0 && Environment.TickCount64 - started < 5000)
        {
            await Task.Delay(10);
        }

        Assert.Equal(1, run.Channel.Completed);
    }

    [Fact]
    public async Task AFailingUpdateIsKeptInTheQueueWhenNoSinkIsRegistered()
    {
        using var run = await FailingRun.StartAsync(retryFailedLeases: true, maxAttempts: 2, withSink: false);

        await Task.Delay(500);

        // Nothing acknowledged it, so the queue keeps it: an unconfigured sink must never look like
        // a successful handoff.
        Assert.Equal(0, run.Channel.Completed);
        Assert.True(run.Channel.Dequeued >= 3, $"The update was handed out {run.Channel.Dequeued} times; it is not being retried.");
    }

    [Fact]
    public async Task AFailingUpdateIsKeptWhenTheSinkThrows()
    {
        using var run = await FailingRun.StartAsync(
            retryFailedLeases: true,
            maxAttempts: 2,
            sink: new ThrowingSink());

        await Task.Delay(500);

        Assert.Equal(0, run.Channel.Completed);
    }

    [Fact]
    public async Task AnUpdateBelowTheCapIsNotDeadLettered()
    {
        using var run = await FailingRun.StartAsync(retryFailedLeases: true, maxAttempts: 99);

        await Task.Delay(400);

        Assert.False(run.Sink!.Received.Task.IsCompleted);
        Assert.Equal(0, run.Channel.Completed);
        Assert.True(run.Channel.Dequeued >= 2, "The update was never redelivered.");
    }

    [Fact]
    public async Task WithoutRetryASingleFailureIsAcknowledgedAndNeverDeadLettered()
    {
        using var run = await FailingRun.StartAsync(retryFailedLeases: false, maxAttempts: 2);

        await Task.Delay(300);

        Assert.Equal(1, run.Channel.Completed);
        Assert.False(run.Sink!.Received.Task.IsCompleted);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheContainerResolvesTheProcessorWithOrWithoutASink(bool withSink)
    {
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.None));
        services.AddCnet(options => options.BotToken = "123456:test-token");
        if (withSink)
        {
            services.AddSingleton<IDeadLetterSink>(new RecordingSink());
        }

        using var provider = services.BuildServiceProvider();

        Assert.Contains(
            provider.GetServices<IHostedService>(),
            service => service is UpdateProcessorService);
    }

    private sealed record DeadLetter(Update Update, int Attempts);

    private sealed class ThrowingSink : IDeadLetterSink
    {
        public ValueTask WriteAsync(Update update, int attempts, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("sink is down");
    }

    private sealed class RecordingSink : IDeadLetterSink
    {
        public TaskCompletionSource<DeadLetter> Received { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ValueTask WriteAsync(Update update, int attempts, CancellationToken cancellationToken = default)
        {
            Received.TrySetResult(new DeadLetter(update, attempts));
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>A channel that redelivers an update whose lease was not acknowledged, like Redis does.</summary>
    private sealed class RedeliveringChannel : IUpdateChannel
    {
        private readonly Channel<Update> _updates = Channel.CreateUnbounded<Update>();
        private readonly Dictionary<int, int> _deliveries = [];
        private int _dequeued;

        public int Dequeued => Volatile.Read(ref _dequeued);

        public int Completed { get; private set; }

        public ValueTask EnqueueAsync(Update update, CancellationToken cancellationToken)
            => _updates.Writer.WriteAsync(update, cancellationToken);

        public async ValueTask<UpdateLease?> DequeueAsync(CancellationToken cancellationToken)
        {
            Update update;
            try
            {
                update = await _updates.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception) when (cancellationToken.IsCancellationRequested)
            {
                return null;
            }

            Interlocked.Increment(ref _dequeued);

            int attempts;
            lock (_deliveries)
            {
                _deliveries[update.Id] = _deliveries.GetValueOrDefault(update.Id) + 1;
                attempts = _deliveries[update.Id];
            }

            var acknowledged = 0;
            var lease = new UpdateLease(update, _ =>
            {
                Interlocked.Exchange(ref acknowledged, 1);
                Completed++;
                return ValueTask.CompletedTask;
            }, attempts);

            _ = Task.Run(async () =>
            {
                await Task.Delay(60, CancellationToken.None);
                if (Volatile.Read(ref acknowledged) == 0)
                {
                    await _updates.Writer.WriteAsync(update, CancellationToken.None);
                }
            }, CancellationToken.None);

            return lease;
        }

        public void Complete() => _updates.Writer.TryComplete();
    }

    private sealed class FailingRun : IDisposable
    {
        private FailingRun(ServiceProvider provider, UpdateProcessorService service, RedeliveringChannel channel, RecordingSink? sink)
        {
            Provider = provider;
            Service = service;
            Channel = channel;
            Sink = sink;
        }

        public ServiceProvider Provider { get; }

        public UpdateProcessorService Service { get; }

        public RedeliveringChannel Channel { get; }

        public RecordingSink? Sink { get; }

        public static async Task<FailingRun> StartAsync(bool retryFailedLeases, int maxAttempts, IDeadLetterSink? sink = null, bool withSink = true)
        {
            var services = new ServiceCollection();
            services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.None));
            services
                .AddCnet(options =>
                {
                    options.BotToken = "123456:test-token";
                    options.RetryFailedLeasedUpdates = retryFailedLeases;
                    options.MaxUpdateAttempts = maxAttempts;
                    options.WorkerConcurrency = 1;
                    options.EnableOutboundThrottle = false;
                })
                .OnMessage(_ => throw new InvalidOperationException("handler failure"));

            var channel = new RedeliveringChannel();
            var recording = sink as RecordingSink;
            if (withSink)
            {
                sink ??= recording = new RecordingSink();
            }
            else
            {
                sink = null;
            }

            services.RemoveAll<IUpdateChannel>();
            services.AddSingleton<IUpdateChannel>(channel);
            if (sink is not null)
            {
                services.AddSingleton(sink);
            }
            services.RemoveAll<ITelegramBotClient>();
            services.AddSingleton<ITelegramBotClient>(new FakeBotClient());

            var provider = services.BuildServiceProvider();
            var service = new UpdateProcessorService(
                channel,
                provider.GetRequiredService<IServiceScopeFactory>(),
                provider.GetRequiredService<IOptions<CnetOptions>>(),
                provider.GetRequiredService<ILogger<UpdateProcessorService>>(),
                deadLetters: sink);

            await service.StartAsync(CancellationToken.None);
            await channel.EnqueueAsync(Update(), CancellationToken.None);

            var started = Environment.TickCount64;
            while (channel.Dequeued == 0 && Environment.TickCount64 - started < 5000)
            {
                await Task.Delay(10);
            }

            return new FailingRun(provider, service, channel, recording);
        }

        public void Dispose()
        {
            Channel.Complete();
            Service.StopAsync(CancellationToken.None).GetAwaiter().GetResult();
            Provider.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    private static Update Update() => new()
    {
        Id = 1,
        Message = new Message
        {
            Id = 1,
            Date = DateTime.UtcNow,
            Chat = new Chat { Id = 1, Type = ChatType.Private },
            From = new User { Id = 1, FirstName = "Test" },
            Text = "hello",
        },
    };
}
