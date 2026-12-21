using System.Threading.Channels;
using Cnet.DependencyInjection;
using Cnet.Pipeline;
using Cnet.Routing;
using Cnet.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;

namespace Cnet.Tests;

/// <summary>
/// A failed handler must not silently look like a successful update: the lease decides whether a
/// distributed queue redelivers, so the outcome has to follow the configured policy.
/// </summary>
public sealed class FailedUpdateAcknowledgementTests
{
    [Fact]
    public async Task FailedHandlerStillCompletesTheLeaseByDefault()
    {
        var processed = await RunFailingUpdateAsync(retryFailedLeases: false);

        Assert.Equal(1, processed.Completed);
    }

    [Fact]
    public async Task FailedHandlerLeavesTheLeaseOpenWhenRetryIsEnabled()
    {
        var processed = await RunFailingUpdateAsync(retryFailedLeases: true);

        Assert.Equal(0, processed.Completed);

        processed.Channel.Complete();
        await processed.Service.StopAsync(CancellationToken.None);
        await processed.Provider.DisposeAsync();
    }

    private static async Task<(int Completed, CountingChannel Channel, UpdateProcessorService Service, ServiceProvider Provider)>
        RunFailingUpdateAsync(bool retryFailedLeases)
    {
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.None));
        services
            .AddCnet(options =>
            {
                options.BotToken = "123456:test-token";
                options.RetryFailedLeasedUpdates = retryFailedLeases;
                options.WorkerConcurrency = 1;
                options.EnableOutboundThrottle = false;
            })
            .OnMessage(_ => throw new InvalidOperationException("handler failure"));

        var channel = new CountingChannel();
        services.RemoveAll<IUpdateChannel>();
        services.AddSingleton<IUpdateChannel>(channel);
        services.RemoveAll<ITelegramBotClient>();
        services.AddSingleton<ITelegramBotClient>(new FakeBotClient());

        var provider = services.BuildServiceProvider();
        var service = new UpdateProcessorService(
            channel,
            provider.GetRequiredService<IServiceScopeFactory>(),
            provider.GetRequiredService<IOptions<CnetOptions>>(),
            provider.GetRequiredService<ILogger<UpdateProcessorService>>());

        await service.StartAsync(CancellationToken.None);
        await channel.EnqueueAsync(Update(), CancellationToken.None);

        var started = Environment.TickCount64;
        while (channel.Dequeued == 0 && Environment.TickCount64 - started < 5000)
        {
            await Task.Delay(10);
        }

        await Task.Delay(150);

        if (!retryFailedLeases)
        {
            await service.StopAsync(CancellationToken.None);
            await provider.DisposeAsync();
        }

        return (channel.Completed, channel, service, provider);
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

    private sealed class CountingChannel : IUpdateChannel
    {
        private readonly Channel<Update> _updates = Channel.CreateUnbounded<Update>();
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
            return new UpdateLease(update, _ =>
            {
                Completed++;
                return ValueTask.CompletedTask;
            });
        }

        public void Complete() => _updates.Writer.TryComplete();
    }
}
