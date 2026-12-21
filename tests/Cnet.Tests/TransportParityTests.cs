using System.Text.Json;
using Cnet.DependencyInjection;
using Cnet.Pipeline;
using Cnet.Routing;
using Cnet.Sessions;
using Cnet.TelegramBot;
using Cnet.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;

namespace Cnet.Tests;

/// <summary>
/// The same bot, defined once, driven through both transports. If a handler's reply produces the
/// same wire request on the engine as it does on Telegram.Bot, the engine is a candidate for 2.0;
/// if not, this is where the difference is found instead of in production.
/// </summary>
public sealed class TransportParityTests
{
    private const string Token = "123456:test-token";

    [Fact]
    public async Task ACommandReplySendsTheSameMessageOnBothTransports()
    {
        var fake = await RunOnFakeAsync(builder => builder
            .OnCommand("start", context => context.ReplyAsync("welcome from cnet")));

        var handler = RecordingHttpHandler.Serving(("sendMessage", "responses/send_message.json"));
        var engine = await RunOnEngineAsync(handler, builder => builder
            .OnCommand("start", context => context.ReplyAsync("welcome from cnet")));

        var fakeSent = Assert.Single(fake.Bot.SentMessages);
        var engineSent = handler.Single("sendMessage");

        Assert.Equal("welcome from cnet", fakeSent.Text);

        using var body = JsonDocument.Parse(engineSent.Body!);
        Assert.Equal(fakeSent.ChatId!.Identifier, body.RootElement.GetProperty("chat_id").GetInt64());
        Assert.Equal(fakeSent.Text, body.RootElement.GetProperty("text").GetString());
        Assert.Equal(1, engine.CommandRequests);
    }

    [Fact]
    public async Task ACallbackAnswersWithTheSameCallOnBothTransports()
    {
        var fake = await RunOnFakeAsync(
            builder => builder.OnCallback("menu", context => context.AnswerAsync("hi")),
            sendCommand: false);

        var handler = RecordingHttpHandler.Serving(("answerCallbackQuery", "responses/true.json"));
        var engine = await RunOnEngineAsync(
            handler,
            builder => builder.OnCallback("menu", context => context.AnswerAsync("hi")),
            sendCommand: false);

        Assert.Single(fake.Bot.Requests, request => request.GetType().Name == "AnswerCallbackQueryRequest");

        var answered = handler.Single("answerCallbackQuery");
        using var body = JsonDocument.Parse(answered.Body!);
        Assert.False(string.IsNullOrEmpty(body.RootElement.GetProperty("callback_query_id").GetString()));
        Assert.Equal(1, engine.CallbackRequests);
    }

    [Fact]
    public async Task AReplyKeyboardReachesTheWireOnTheEngine()
    {
        var handler = RecordingHttpHandler.Serving(("sendMessage", "responses/send_message.json"));
        await using var provider = BuildEngineProvider(handler, builder => builder
            .OnCommand("menu", context => context.ReplyAsync(
                "choose",
                new Telegram.Bot.Types.ReplyMarkups.InlineKeyboardMarkup(
                    Telegram.Bot.Types.ReplyMarkups.InlineKeyboardButton.WithCallbackData("A", "a"),
                    Telegram.Bot.Types.ReplyMarkups.InlineKeyboardButton.WithUrl("B", "https://example.com")))));

        await DispatchAsync(provider, Update("/menu", id: 3));

        using var body = JsonDocument.Parse(handler.Single("sendMessage").Body!);
        var keyboard = body.RootElement.GetProperty("reply_markup").GetProperty("inline_keyboard")[0];

        Assert.Equal(2, keyboard.GetArrayLength());
        Assert.Equal("a", keyboard[0].GetProperty("callback_data").GetString());
        Assert.Equal("https://example.com", keyboard[1].GetProperty("url").GetString());
        Assert.Equal("Html", body.RootElement.GetProperty("parse_mode").GetString());
    }

    [Fact]
    public async Task ASessionFlowKeepsItsStateOnTheEngine()
    {
        var handler = RecordingHttpHandler.Serving(("sendMessage", "responses/send_message.json"));

        var provider = BuildEngineProvider(handler, builder => builder
            .OnCommand("form", async context =>
            {
                await context.Session().SetStateAsync("awaiting");
                await context.ReplyAsync("name?");
            })
            .OnState("awaiting", async context =>
            {
                await context.Session().SetAsync("name", context.Text);
                var name = await context.Session().GetAsync<string>("name");
                await context.Session().ClearAsync();
                await context.ReplyAsync("hello " + name);
            }));

        await DispatchAsync(provider, Update("/form", id: 1));
        await DispatchAsync(provider, Update("Ada", id: 2));

        var bodies = handler.Requests
            .Where(request => request.Method == "sendMessage")
            .Select(request => JsonDocument.Parse(request.Body!).RootElement.GetProperty("text").GetString())
            .ToArray();

        Assert.Equal("name?", bodies[0]);
        Assert.Equal("hello Ada", bodies[1]);
        Assert.Equal(2, bodies.Length);
        await provider.DisposeAsync();
    }

    [Fact]
    public async Task A429OnTheEngineUsesTheRuntimeRetryPolicy()
    {
        var handler = new SequencedHandler(
            ("errors/429.json", System.Net.HttpStatusCode.OK),
            ("responses/send_message.json", System.Net.HttpStatusCode.OK));

        await using var provider = BuildEngineProvider(handler, builder => builder
            .OnCommand("start", context => context.ReplyAsync("welcome")));

        await DispatchAsync(provider, Update("/start", id: 4));

        Assert.Equal(2, handler.Count);
    }

    private sealed class SequencedHandler(params (string Fixture, System.Net.HttpStatusCode Status)[] responses) : HttpMessageHandler
    {
        private int _index;

        public int Count => _index;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var (fixture, status) = responses[Math.Min(_index, responses.Length - 1)];
            _index++;
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(Fixtures.Read(fixture), System.Text.Encoding.UTF8, "application/json"),
            });
        }
    }

    private static async Task<BotTestHarness> RunOnFakeAsync(
        Func<CnetBuilder, CnetBuilder> configure,
        bool sendCommand = true)
    {
        var harness = new BotTestHarness(services =>
        {
            var builder = services.AddCnet(options =>
            {
                options.BotToken = Token;
                options.EnableOutboundThrottle = false;
            });

            configure(builder);
        });

        if (sendCommand)
        {
            await harness.SendCommandAsync("start");
        }
        else
        {
            await harness.SendCallbackAsync("menu:home");
        }

        return harness;
    }

    private static async Task<(int CommandRequests, int CallbackRequests)> RunOnEngineAsync(
        RecordingHttpHandler handler,
        Func<CnetBuilder, CnetBuilder> configure,
        bool sendCommand = true)
    {
        await using var provider = BuildEngineProvider(handler, configure);

        if (sendCommand)
        {
            await DispatchAsync(provider, Update("/start", id: 1));
            return (1, 0);
        }

        await DispatchAsync(provider, CallbackUpdate("menu:home", id: 2));
        return (0, 1);
    }

    private static ServiceProvider BuildEngineProvider(
        HttpMessageHandler handler,
        Func<CnetBuilder, CnetBuilder> configure)
    {
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.None));

        var cnet = services.AddCnet(options =>
        {
            options.BotToken = Token;
            options.EnableOutboundThrottle = false;
        });

        configure(cnet);
        cnet.UseCnetTransport(new HttpClient(handler));

        return services.BuildServiceProvider();
    }

    private static async Task DispatchAsync(IServiceProvider provider, Update update)
    {
        await using var scope = provider.CreateAsyncScope();
        var client = scope.ServiceProvider.GetRequiredService<CnetClient>();
        var context = new UpdateContext(update, client, scope.ServiceProvider, CancellationToken.None);
        await scope.ServiceProvider.GetRequiredService<UpdatePipeline>().ExecuteAsync(context);
    }

    private static Update Update(string text, int id) => new()
    {
        Id = id,
        Message = new Message
        {
            Id = id,
            Date = DateTime.UtcNow,
            Chat = new Chat { Id = 100, Type = ChatType.Private },
            From = new User { Id = 100, FirstName = "Test" },
            Text = text,
        },
    };

    private static Update CallbackUpdate(string data, int id) => new()
    {
        Id = id,
        CallbackQuery = new CallbackQuery
        {
            Id = "callback-" + id,
            From = new User { Id = 100, FirstName = "Test" },
            Data = data,
            ChatInstance = "ci",
            Message = new Message
            {
                Id = 1,
                Date = DateTime.UtcNow,
                Chat = new Chat { Id = 100, Type = ChatType.Private },
            },
        },
    };
}
