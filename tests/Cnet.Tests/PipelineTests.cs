using Cnet.DependencyInjection;
using Cnet.Pipeline;
using Cnet.Routing;
using Cnet.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Cnet.Tests;

public sealed class PipelineTests
{
    [Fact]
    public async Task RunsMiddlewareInRegistrationOrder()
    {
        var calls = new List<string>();
        var router = new CnetRouter();
        router.AddMessageHandler(_ => Task.CompletedTask);

        await using var harness = new BotTestHarness(services =>
        {
            services.AddCnet(options => options.BotToken = "123456:test-token");
            services.AddScoped<IUpdateMiddleware>(_ => new OrderMiddleware("outer", calls));
            services.AddScoped<IUpdateMiddleware>(_ => new OrderMiddleware("inner", calls));
            services.AddSingleton(router);
        });

        await harness.SendTextAsync("hello");

        Assert.Equal(["outer", "inner"], calls);
    }

    [Fact]
    public async Task ReplayGuardDropsDuplicateUpdateIds()
    {
        var handled = 0;
        var router = new CnetRouter();
        router.AddMessageHandler(_ =>
        {
            Interlocked.Increment(ref handled);
            return Task.CompletedTask;
        });

        await using var harness = new BotTestHarness(services =>
        {
            services.AddCnet(options => options.BotToken = "123456:test-token");
            services.AddSingleton<IReplayGuard, InMemoryReplayGuard>();
            services.AddScoped<IUpdateMiddleware, ReplayGuardMiddleware>();
            services.AddSingleton(router);
        });

        var update = new Telegram.Bot.Types.Update
        {
            Id = 42,
            Message = TestMessages.Text("duplicate"),
        };

        await harness.DispatchAsync(update);
        await harness.DispatchAsync(update);

        Assert.Equal(1, handled);
    }

    [Fact]
    public async Task ReplayGuardEvictsOldEntries()
    {
        var guard = new InMemoryReplayGuard();

        for (var id = 1; id <= 100_000; id++)
        {
            Assert.True(await guard.TryRegisterAsync(id));
        }

        Assert.False(await guard.TryRegisterAsync(100_000));

        for (var id = 100_001; id <= 300_000; id++)
        {
            Assert.True(await guard.TryRegisterAsync(id));
        }

        Assert.False(await guard.TryRegisterAsync(300_000));
        Assert.True(await guard.TryRegisterAsync(150_000));
    }

    [Fact]
    public async Task RateLimiterCountsPerUserWindow()
    {
        var limiter = new InboundRateLimitState(2);

        Assert.True(await limiter.TryRegisterAsync(1));
        Assert.True(await limiter.TryRegisterAsync(1));
        Assert.False(await limiter.TryRegisterAsync(1));
        Assert.True(await limiter.TryRegisterAsync(2));
    }

    [Fact]
    public async Task ReplacingContextInsideMiddlewareKeepsTheChainWorking()
    {
        var handled = false;
        var router = new CnetRouter();
        router.AddMessageHandler(_ =>
        {
            handled = true;
            return Task.CompletedTask;
        });

        await using var harness = new BotTestHarness(services =>
        {
            services.AddCnet(options => options.BotToken = "123456:test-token");
            services.AddScoped<IUpdateMiddleware, ReplacingMiddleware>();
            services.AddSingleton(router);
        });

        await harness.SendTextAsync("hello");

        Assert.True(handled);
    }

    [Fact]
    public async Task ErrorHandlersRunWhenAHandlerThrows()
    {
        var errors = new List<Exception>();
        var router = new CnetRouter();
        router.AddMessageHandler(_ => throw new InvalidOperationException("boom"));

        await using var harness = new BotTestHarness(services =>
        {
            services.AddCnet(options => options.BotToken = "123456:test-token");
            services.AddSingleton(router);
            services.AddOptions<ErrorHandlers>().Configure(handlers =>
                handlers.Handlers.Add(context =>
                {
                    errors.Add(context.Exception);
                    return Task.CompletedTask;
                }));
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() => harness.SendTextAsync("hello"));
        Assert.Empty(errors);
    }
}

internal sealed class OrderMiddleware(string name, List<string> calls) : IUpdateMiddleware
{
    public async Task InvokeAsync(UpdateContext context, UpdateStep nextStep)
    {
        calls.Add(name);
        await nextStep(context);
    }
}

internal sealed class ReplacingMiddleware : IUpdateMiddleware
{
    public Task InvokeAsync(UpdateContext context, UpdateStep nextStep)
        => nextStep(new UpdateContext(context.Update, context.Client, context.Services, context.CancellationToken));
}
