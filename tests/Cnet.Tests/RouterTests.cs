using Cnet.DependencyInjection;
using Cnet.Routing;
using Cnet.Sessions;
using Cnet.Testing;
using Microsoft.Extensions.DependencyInjection;
using Telegram.Bot.Types.Enums;

namespace Cnet.Tests;

public sealed class RouterTests
{
    [Fact]
    public async Task BatchedRegistrationsPreserveOverridesAndAllowDynamicUpdates()
    {
        var calls = new List<string>();
        await using var harness = new BotTestHarness(services => services
            .AddCnet(options => options.BotToken = "123456:test")
            .OnCommand("start", _ => { calls.Add("old"); return Task.CompletedTask; })
            .OnCommand("START", _ => { calls.Add("new"); return Task.CompletedTask; })
            .OnCallback("menu", _ => { calls.Add("short"); return Task.CompletedTask; })
            .OnCallback("menu:settings", _ => { calls.Add("old callback"); return Task.CompletedTask; })
            .OnCallback("menu:settings", _ => { calls.Add("new callback"); return Task.CompletedTask; }));

        await harness.SendCommandAsync("start");
        await harness.SendCallbackAsync("menu:settings:audio");
        var router = harness.Services.GetRequiredService<CnetRouter>();
        router.AddCommand("start", _ => { calls.Add("dynamic"); return Task.CompletedTask; });
        router.AddCallback("menu:settings:audio", _ => { calls.Add("longer"); return Task.CompletedTask; });
        await harness.SendCommandAsync("start");
        await harness.SendCallbackAsync("menu:settings:audio");
        await harness.SendCallbackAsync("menu:home");

        Assert.Equal(["new", "new callback", "dynamic", "longer", "short"], calls);
    }

    [Fact]
    public async Task RoutesCommandsCaseInsensitivelyAndStripsBotMention()
    {
        var calls = new List<string>();
        var router = new CnetRouter();
        router.AddCommand("/start", context =>
        {
            calls.Add(context.Command + ":" + context.Arguments);
            return Task.CompletedTask;
        });

        await using var pump = new RouterPump(router);

        await pump.SendAsync("/START@some_bot now");
        await pump.SendAsync("/start");

        Assert.Equal(["start:now", "start:"], calls);
    }

    [Fact]
    public async Task PrefersLongestCallbackPrefix()
    {
        var calls = new List<string>();
        var router = new CnetRouter();
        router.AddCallback("menu", context =>
        {
            calls.Add("menu:" + context.Payload);
            return Task.CompletedTask;
        });
        router.AddCallback("menu:settings", context =>
        {
            calls.Add("settings:" + context.Payload);
            return Task.CompletedTask;
        });

        await using var pump = new RouterPump(router);

        await pump.SendCallbackAsync("menu:settings:audio");
        await pump.SendCallbackAsync("menu:home");

        Assert.Equal(["settings::audio", "menu::home"], calls);
    }

    [Fact]
    public async Task MatchesPrefixesThatDoNotEndOnASeparator()
    {
        var calls = new List<string>();
        var router = new CnetRouter();
        router.AddCallback("menu:set", context =>
        {
            calls.Add("set:" + context.Payload);
            return Task.CompletedTask;
        });
        router.AddCallback("menu:settings", context =>
        {
            calls.Add("settings:" + context.Payload);
            return Task.CompletedTask;
        });

        await using var pump = new RouterPump(router);

        await pump.SendCallbackAsync("menu:settings:audio");
        await pump.SendCallbackAsync("menu:set:theme");
        await pump.SendCallbackAsync("menu:ho");

        Assert.Equal(["settings::audio", "set::theme"], calls);
    }

    [Fact]
    public async Task EmptyPrefixActsAsACatchAll()
    {
        var calls = new List<string>();
        var router = new CnetRouter();
        router.AddCallback(string.Empty, context =>
        {
            calls.Add("any:" + context.Payload);
            return Task.CompletedTask;
        });
        router.AddCallback("menu", context =>
        {
            calls.Add("menu:" + context.Payload);
            return Task.CompletedTask;
        });

        await using var pump = new RouterPump(router);

        await pump.SendCallbackAsync("menu:home");
        await pump.SendCallbackAsync("other");

        Assert.Equal(["menu::home", "any:other"], calls);
    }

    [Fact]
    public async Task AnswersUnhandledCallbacks()
    {
        var router = new CnetRouter();

        await using var pump = new RouterPump(router);
        await pump.SendCallbackAsync("orphan");

        Assert.Contains(
            pump.Harness.Bot.SentRequests,
            request => request.GetType().Name == "AnswerCallbackQueryRequest");
    }

    [Fact]
    public async Task StateHandlerWinsOverPlainMessageHandlers()
    {
        var calls = new List<string>();
        var router = new CnetRouter();
        router.AddCommand("enter", async context =>
        {
            await context.Session().SetStateAsync("awaiting");
        });
        router.AddStateHandler("awaiting", async context =>
        {
            calls.Add("state:" + context.Text);
            await context.Session().SetStateAsync(null);
        });
        router.AddMessageHandler(context =>
        {
            calls.Add("message:" + context.Text);
            return Task.CompletedTask;
        });

        await using var pump = new RouterPump(router);

        await pump.Harness.SendCommandAsync("enter");
        await pump.Harness.SendTextAsync("in state");
        await pump.Harness.SendTextAsync("after clearing");

        Assert.Equal(["state:in state", "message:after clearing"], calls);
    }

    [Fact]
    public async Task RoutesMessagesToAllMessageHandlersInOrder()
    {
        var calls = new List<string>();
        var router = new CnetRouter();
        router.AddMessageHandler(_ =>
        {
            calls.Add("first");
            return Task.CompletedTask;
        });
        router.AddMessageHandler(_ =>
        {
            calls.Add("second");
            return Task.CompletedTask;
        });

        await using var pump = new RouterPump(router);
        await pump.Harness.SendTextAsync("hello");

        Assert.Equal(["first", "second"], calls);
    }

    [Fact]
    public async Task RoutesUpdateHandlersByType()
    {
        var types = new List<UpdateType>();
        var router = new CnetRouter();
        router.AddUpdateHandler(UpdateType.Message, context =>
        {
            types.Add(context.Update.Type);
            return Task.CompletedTask;
        });

        await using var pump = new RouterPump(router);
        await pump.Harness.SendTextAsync("hello");

        Assert.Equal([UpdateType.Message], types);
    }

    [Fact]
    public async Task RoutesAlbumsToEveryAlbumHandler()
    {
        var counts = new List<int>();
        var router = new CnetRouter();
        router.AddAlbumHandler(context =>
        {
            counts.Add(context.Messages.Count);
            return Task.CompletedTask;
        });

        await using var pump = new RouterPump(router);
        var album = new List<Telegram.Bot.Types.Message>
        {
            TestMessages.Text("photo a", chatId: 7, messageId: 1, userId: 7),
            TestMessages.Text("photo b", chatId: 7, messageId: 2, userId: 7),
        };

        await pump.RouteAlbumAsync(album);

        Assert.Equal([2], counts);
    }
}

internal sealed class RouterPump : IAsyncDisposable
{
    public RouterPump(CnetRouter router)
    {
        Harness = new BotTestHarness(services =>
        {
            services.AddCnet(options => options.BotToken = "123456:test-token");
            services.AddSingleton(router);
        });
    }

    public BotTestHarness Harness { get; }

    public Task SendAsync(string text) => Harness.SendTextAsync(text);

    public Task SendCallbackAsync(string data) => Harness.SendCallbackAsync(data);

    public async Task RouteAlbumAsync(IReadOnlyList<Telegram.Bot.Types.Message> album)
    {
        var router = Harness.Services.GetRequiredService<CnetRouter>();
        var client = Harness.Services.GetRequiredService<CnetClient>();
        await router.RouteAlbumAsync(new Cnet.Albums.AlbumContext(album, client, Harness.Services, CancellationToken.None));
    }

    public ValueTask DisposeAsync() => Harness.DisposeAsync();
}

internal static class TestMessages
{
    public static Telegram.Bot.Types.Message Text(string text, long chatId = 100, int messageId = 1, long userId = 100)
        => new()
        {
            Id = messageId,
            Date = DateTime.UtcNow,
            Chat = new Telegram.Bot.Types.Chat { Id = chatId, Type = ChatType.Private },
            From = new Telegram.Bot.Types.User { Id = userId, FirstName = "Test" },
            Text = text,
        };
}
