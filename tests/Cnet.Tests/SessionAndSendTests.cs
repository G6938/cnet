using Cnet.DependencyInjection;
using Cnet.Keyboards;
using Cnet.Routing;
using Cnet.Sessions;
using Cnet.Testing;
using Cnet.Throttling;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Telegram.Bot.Types.Enums;

namespace Cnet.Tests;

public sealed class SessionAndSendTests
{
    [Fact]
    public async Task SessionRoundTripsStateAndData()
    {
        var storage = new InMemorySessionStorage();
        var session = new Session(storage, "key", CancellationToken.None);

        Assert.Null(await session.GetStateAsync());

        await session.SetStateAsync("awaiting");
        await session.SetAsync("name", "Ada");
        await session.SetAsync("count", 42);

        Assert.Equal("awaiting", await new Session(storage, "key", CancellationToken.None).GetStateAsync());
        Assert.Equal("Ada", await new Session(storage, "key", CancellationToken.None).GetAsync<string>("name"));
        Assert.Equal(42, await new Session(storage, "key", CancellationToken.None).GetAsync<int>("count"));

        await session.ClearAsync();
        Assert.Null(await session.GetStateAsync());
    }

    [Fact]
    public async Task ExpiredSessionsAreDropped()
    {
        var storage = new InMemorySessionStorage();
        await storage.SetAsync("key", "value", TimeSpan.FromMilliseconds(-1));

        Assert.Null(await storage.GetAsync("key"));
    }

    [Fact]
    public void KeyboardBuilderCreatesRowsAndSkipsEmptyOnes()
    {
        var keyboard = Keyboard.Inline()
            .Row().Callback("A", "a").Url("B", "https://example.com")
            .Row()
            .Row().Callback("C", "c")
            .Build();

        Assert.Equal(2, keyboard.InlineKeyboard.Count());
        Assert.Equal(2, keyboard.InlineKeyboard.First().Count());
        Assert.Single(keyboard.InlineKeyboard.Last());
    }

    [Fact]
    public async Task TypingSendsChatAction()
    {
        var router = new CnetRouter();
        router.AddMessageHandler(context => context.TypingAsync());

        await using var harness = new BotTestHarness(services =>
        {
            services.AddCnet(options => options.BotToken = "123456:test-token");
            services.AddSingleton(router);
        });

        await harness.SendTextAsync("hello");

        Assert.Single(harness.Bot.SentRequests, request => request.GetType().Name == "SendChatActionRequest");
    }

    [Fact]
    public async Task RepliesCarryParseModeAndReplyTarget()
    {
        var router = new CnetRouter();
        router.AddMessageHandler(context => context.ReplyQuotedAsync("<b>hi</b>"));

        await using var harness = new BotTestHarness(services =>
        {
            services.AddCnet(options => options.BotToken = "123456:test-token");
            services.AddSingleton(router);
        });

        await harness.SendTextAsync("hello", replyToMessageId: 5);

        var request = Assert.Single(harness.Bot.SentMessages);
        Assert.Equal(ParseMode.Html, request.ParseMode);
        Assert.NotNull(request.ReplyParameters);
        Assert.True(request.ReplyParameters.AllowSendingWithoutReply);
        Assert.True(request.ReplyParameters.MessageId > 0);
    }

    [Fact]
    public async Task ThrottleDisabledSkipsWaiting()
    {
        var throttle = new OutboundThrottle(Options.Create(new CnetOptions { EnableOutboundThrottle = false }));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        for (var i = 0; i < 100; i++)
        {
            await throttle.WaitAsync(1, cancellation.Token);
        }
    }

    [Fact]
    public async Task ThrottleEnforcesPerChatInterval()
    {
        var throttle = new OutboundThrottle(Options.Create(new CnetOptions
        {
            OutboundPerChatIntervalMilliseconds = 50,
            OutboundGlobalPerSecond = 1000,
        }));

        var start = Environment.TickCount64;
        await throttle.WaitAsync(1);
        await throttle.WaitAsync(1);
        var elapsed = Environment.TickCount64 - start;

        Assert.True(elapsed >= 40, $"expected the second send to wait, waited {elapsed}ms");
    }
}
