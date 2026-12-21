using Cnet.Pipeline;
using Cnet.DependencyInjection;
using Cnet.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Telegram.Bot.Types;

namespace Cnet.Tests;

public sealed class ReplayRecoveryTests
{
    [Fact]
    public void ReleasedUpdateCanBeRegisteredAgainWithoutStaleQueueEviction()
    {
        var guard = new InMemoryReplayGuard();
        Assert.True(guard.TryRegister(1));
        guard.Release(1);
        Assert.True(guard.TryRegister(1));
        for (var i = 0; i < 6249; i++)
        {
            Assert.True(guard.TryRegister(17 + 16 * i));
        }

        Assert.False(guard.TryRegister(1));
        Assert.True(guard.TryRegister(100001));
        Assert.True(guard.TryRegister(1));
    }
    [Fact]
    public async Task FailedLeaseIsRedeliveredAndAcknowledgedOnlyAfterSuccess()
    {
        var channel = new RedeliveryChannel();
        var attempts = 0;
        await using var harness = new BotTestHarness(services =>
        {
            services.AddSingleton<IUpdateChannel>(channel);
            services.AddCnet(options =>
            {
                options.BotToken = "123456:test";
                options.WorkerConcurrency = 1;
                options.RetryFailedLeasedUpdates = true;
            }).UseReplayGuard().OnMessage(_ =>
            {
                attempts++;
                return attempts == 1 ? Task.FromException(new InvalidOperationException("failed")) : Task.CompletedTask;
            });
        });

        var processor = harness.Services.GetServices<IHostedService>().OfType<UpdateProcessorService>().Single();
        await processor.StartAsync(CancellationToken.None);
        await processor.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(2, attempts);
        Assert.Equal(1, channel.Acknowledged);
        Assert.Equal(0, channel.AcknowledgedBeforeRedelivery);
    }

    private sealed class RedeliveryChannel : IUpdateChannel
    {
        private int _deliveries;
        public int Acknowledged { get; private set; }
        public int AcknowledgedBeforeRedelivery { get; private set; }
        public ValueTask EnqueueAsync(Update update, CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask<UpdateLease?> DequeueAsync(CancellationToken cancellationToken)
        {
            if (++_deliveries > 2) return ValueTask.FromResult<UpdateLease?>(null);
            if (_deliveries == 2) AcknowledgedBeforeRedelivery = Acknowledged;
            var update = new Update { Id = 42, Message = TestMessages.Text("hello") };
            return ValueTask.FromResult<UpdateLease?>(new UpdateLease(update, _ =>
            {
                Acknowledged++;
                return ValueTask.CompletedTask;
            }));
        }
        public void Complete() { }
    }
}
