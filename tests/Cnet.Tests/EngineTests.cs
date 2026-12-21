using System.Collections.Concurrent;
using Cnet.DependencyInjection;
using Cnet.Pipeline;
using Cnet.Routing;
using Cnet.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Update = Telegram.Bot.Types.Update;

namespace Cnet.Tests;

public sealed class EngineTests
{
    [BotCommand("generated")]
    internal static async Task Start(CommandContext context)
        => await context.ReplyAsync(context.Command + ":" + context.Arguments);

    [BotCommand("simple")]
    internal static async Task Simple(MessageContext context)
        => await context.ReplyAsync(context.Text!);

    [Fact]
    public async Task GeneratedHandlersReceiveCommandAndMessage()
    {
        await using var harness = new BotTestHarness(services =>
            services.AddCnet(o => o.BotToken = "123456:test").MapGeneratedCommands());
        await harness.SendTextAsync("/GENERATED@bot value");
        await harness.SendTextAsync("/simple");
        Assert.Equal(["generated:value", "/simple"], harness.Bot.SentMessages.Select(m => m.Text));
    }

    [Fact]
    public async Task ScopedMiddlewareIsResolvedAndDisposedForEachUpdate()
    {
        var seen = new List<ScopedMiddleware>();
        await using var harness = new BotTestHarness(services =>
        {
            services.AddScoped<ScopedMiddleware>();
            services.AddScoped<IUpdateMiddleware>(sp => sp.GetRequiredService<ScopedMiddleware>());
            services.AddCnet(o => o.BotToken = "123456:test").OnCommand("go", ctx =>
            {
                seen.Add(ctx.Services.GetRequiredService<ScopedMiddleware>());
                return Task.CompletedTask;
            });
        });

        await harness.SendCommandAsync("go");
        await harness.SendCommandAsync("go");
        Assert.Equal(2, seen.Count);
        Assert.NotSame(seen[0], seen[1]);
        Assert.All(seen, item => Assert.True(item.Invoked && item.Disposed));
    }

    private sealed class ScopedMiddleware : IUpdateMiddleware, IAsyncDisposable
    {
        public bool Invoked { get; private set; }
        public bool Disposed { get; private set; }

        public Task InvokeAsync(UpdateContext context, UpdateStep nextStep)
        {
            Invoked = true;
            return nextStep(context);
        }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task LazyScopesCreateOneServicePerUpdateAndDisposeIt()
    {
        await using var harness = new BotTestHarness(services =>
        {
            services.AddScoped<ScopedMiddleware>();
            services.AddCnet(o => o.BotToken = "123456:test").UseLazyScopes();
        });
        var lazy = harness.Services.GetRequiredService<LazyUpdateScopes>();
        ScopedMiddleware first;
        await using (var deferred = lazy.Open())
        {
            first = deferred.GetRequiredService<ScopedMiddleware>();
            Assert.Same(first, deferred.GetRequiredService<ScopedMiddleware>());
            Assert.False(first.Disposed);
        }

        Assert.True(first.Disposed);
        await using var second = lazy.Open();
        Assert.NotSame(first, second.GetRequiredService<ScopedMiddleware>());
    }

    [Fact]
    public async Task LazyScopesRejectScopedMiddleware()
    {
        await using var harness = new BotTestHarness(services => services
            .AddCnet(o => o.BotToken = "123456:test").UseLazyScopes().Use<ScopedMiddleware>());
        Assert.Throws<InvalidOperationException>(() => harness.Services.GetRequiredService<LazyUpdateScopes>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DequeueOrderSurvivesSlowMiddlewareAndHandlerFailure(bool leased)
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var other = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = new ConcurrentQueue<int>();
        var leases = new LeaseChannel();
        await using var harness = new BotTestHarness(services =>
        {
            services.AddSingleton<IUpdateMiddleware>(new SlowFirst(release.Task));
            if (leased)
            {
                services.AddSingleton<IUpdateChannel>(leases);
            }

            services.AddCnet(o =>
            {
                o.BotToken = "123456:test";
                o.WorkerConcurrency = 3;
            }).UseChatIsolation().OnMessage(ctx =>
            {
                if (ctx.ChatId == 2)
                {
                    other.TrySetResult();
                    return Task.CompletedTask;
                }

                calls.Enqueue(ctx.Update.Id);
                return ctx.Update.Id == 5 ? Task.FromException(new InvalidOperationException()) : Task.CompletedTask;
            });
        });

        var processor = harness.Services.GetServices<IHostedService>().OfType<UpdateProcessorService>().Single();
        var queue = harness.Services.GetRequiredService<IUpdateChannel>();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        foreach (var id in new[] { 9, 5, 3, 7 })
        {
            await queue.EnqueueAsync(new Update { Id = id, Message = TestMessages.Text("hi", id == 7 ? 2 : 1) }, limit.Token);
        }

        queue.Complete();
        await processor.StartAsync(limit.Token);
        try
        {
            await other.Task.WaitAsync(limit.Token);
            Assert.Empty(calls);
        }
        finally
        {
            release.TrySetResult();
        }

        await processor.ExecuteTask!.WaitAsync(limit.Token);
        Assert.Equal([9, 5, 3], calls);
        if (leased)
        {
            Assert.Equal([9, 5, 3], leases.Acknowledged.Where(id => id != 7));
            Assert.Equal(4, leases.Acknowledged.Count);
        }
    }

    private sealed class SlowFirst(Task release) : IUpdateMiddleware
    {
        public async Task InvokeAsync(UpdateContext context, UpdateStep nextStep)
        {
            if (context.Update.Id == 9)
            {
                await release.WaitAsync(context.CancellationToken);
            }

            await nextStep(context);
        }
    }

    private sealed class LeaseChannel : IUpdateChannel
    {
        private readonly Queue<Update> _updates = new();
        public ConcurrentQueue<int> Acknowledged { get; } = new();

        public ValueTask EnqueueAsync(Update update, CancellationToken cancellationToken)
        {
            _updates.Enqueue(update);
            return ValueTask.CompletedTask;
        }

        public ValueTask<UpdateLease?> DequeueAsync(CancellationToken cancellationToken)
            => ValueTask.FromResult(_updates.TryDequeue(out var update) ? new UpdateLease(update, _ =>
            {
                Acknowledged.Enqueue(update.Id);
                return ValueTask.CompletedTask;
            }) : null);

        public void Complete() { }
    }
}
