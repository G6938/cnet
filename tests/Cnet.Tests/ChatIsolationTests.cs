using Cnet.DependencyInjection;
using Cnet.Pipeline;
using Cnet.Routing;
using Cnet.Testing;
using Microsoft.Extensions.DependencyInjection;
using Telegram.Bot.Types;

namespace Cnet.Tests;

public sealed class ChatIsolationTests
{
    [Fact]
    public async Task SameChatNeverRunsConcurrently()
    {
        var concurrent = 0;
        var peak = 0;
        var router = new CnetRouter();
        router.AddMessageHandler(async _ =>
        {
            var now = Interlocked.Increment(ref concurrent);
            InterlockedMax(ref peak, now);
            await Task.Delay(15);
            Interlocked.Decrement(ref concurrent);
        });

        await using var harness = new BotTestHarness(services => services
            .AddCnet(options => options.BotToken = "123456:test-token")
            .UseChatIsolation()
            .OnMessage(_ => Task.CompletedTask));

        var pipeline = BuildIsolatedPipeline(harness, router);

        await Task.WhenAll(Enumerable.Range(0, 8).Select(index => pipeline(new Update
        {
            Id = index + 1,
            Message = TestMessages.Text("hello", chatId: 42, messageId: index + 1, userId: 42),
        })));

        Assert.Equal(1, peak);
    }

    [Fact]
    public async Task DifferentChatsRunInParallel()
    {
        var router = new CnetRouter();
        router.AddMessageHandler(_ => Task.Delay(60));

        await using var harness = new BotTestHarness(services => services
            .AddCnet(options => options.BotToken = "123456:test-token")
            .UseChatIsolation()
            .OnMessage(_ => Task.CompletedTask));

        var pipeline = BuildIsolatedPipeline(harness, router);

        var started = Environment.TickCount64;
        await Task.WhenAll(Enumerable.Range(0, 6).Select(index => pipeline(new Update
        {
            Id = index + 1,
            Message = TestMessages.Text("hello", chatId: 1000 + index, messageId: index + 1, userId: 1),
        })));

        var elapsed = Environment.TickCount64 - started;

        Assert.True(elapsed < 200, $"independent chats should overlap, took {elapsed}ms");
    }

    [Fact]
    public async Task GatePoolReleasesIdleGates()
    {
        var pool = new ChatGatePool();

        for (var i = 0; i < 3; i++)
        {
            using var lease = await pool.EnterAsync(1);
            Assert.Equal(1, pool.TrackedChats);
        }

        using (await pool.EnterAsync(2))
        {
            Assert.Equal(1, pool.TrackedChats);
        }

        Assert.Equal(0, pool.TrackedChats);
    }

    [Fact]
    public async Task GatePoolReuseIsCorrectAcrossManyChats()
    {
        var pool = new ChatGatePool();
        var counter = 0;

        await Task.WhenAll(Enumerable.Range(0, 512).Select(chatId => Task.Run(async () =>
        {
            for (var i = 0; i < 200; i++)
            {
                using var lease = await pool.EnterAsync(chatId % 16);
                Interlocked.Increment(ref counter);
            }
        })));

        Assert.Equal(512 * 200, counter);
        Assert.Equal(0, pool.TrackedChats);
    }

    private static Func<Update, Task> BuildIsolatedPipeline(BotTestHarness harness, CnetRouter router)
    {
        router.AddMessageHandler(_ => Task.CompletedTask);
        var client = harness.Services.GetRequiredService<CnetClient>();
        var pool = harness.Services.GetRequiredService<ChatGatePool>();
        var middleware = new ChatIsolationMiddleware(pool);

        return async update =>
        {
            var context = new UpdateContext(update, client, harness.Services, CancellationToken.None);
            await middleware.InvokeAsync(context, ctx => router.RouteAsync(ctx));
        };
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int current;
        while ((current = Volatile.Read(ref target)) < value
               && Interlocked.CompareExchange(ref target, value, current) != current)
        {
        }
    }
}
