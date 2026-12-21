using System.Text.Json;
using Cnet.DependencyInjection;
using Cnet.Pipeline;
using Cnet.Routing;
using Cnet.TelegramBot;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;

namespace Cnet.Tests;

/// <summary>
/// Runtime shapes on the engine transport: middleware order, an edit, a delete and a chat action in
/// one handler. Each produces a real HTTP request through the adapter, so this is the closest test to
/// a deployed bot without a live token.
/// </summary>
public sealed class EngineRuntimeScenarioTests
{
    private const string Token = "123456:test-token";

    [Fact]
    public async Task MiddlewareEditsAndDeletesTravelThroughTheEngine()
    {
        var order = new List<string>();
        var handler = RecordingHttpHandler.Serving(
            ("sendMessage", "responses/send_message.json"),
            ("editMessageText", "responses/edit_message.json"),
            ("deleteMessage", "responses/true.json"),
            ("sendChatAction", "responses/true.json"));

        await using var provider = Build(handler, builder => builder
            .Use<TraceMiddleware>()
            .OnCommand("post", async context =>
            {
                order.Add("handler");
                await context.Client.SendChatActionAsync(context.ChatId, ChatAction.Typing);
                var messageId = await context.ReplyAsync("draft");
                await context.Client.EditTextAsync(context.ChatId, messageId, "final");
                await context.Client.DeleteMessageAsync(context.ChatId, messageId);
            }));

        provider.GetRequiredService<MiddlewareLog>().Entries = order;
        await DispatchAsync(provider, Command("post", id: 1));

        Assert.Equal(["middleware", "handler"], order);
        Assert.Equal(
            ["sendChatAction", "sendMessage", "editMessageText", "deleteMessage"],
            handler.Requests.Select(request => request.Method));

        using var action = JsonDocument.Parse(handler.Single("sendChatAction").Body!);
        Assert.Equal("typing", action.RootElement.GetProperty("action").GetString());

        using var edit = JsonDocument.Parse(handler.Single("editMessageText").Body!);
        Assert.Equal("final", edit.RootElement.GetProperty("text").GetString());
        Assert.Equal("Html", edit.RootElement.GetProperty("parse_mode").GetString());
    }

    private sealed class TraceMiddleware(MiddlewareLog log) : IUpdateMiddleware
    {
        public async Task InvokeAsync(UpdateContext context, UpdateStep nextStep)
        {
            log.Entries?.Add("middleware");
            await nextStep(context);
        }
    }

    private sealed class MiddlewareLog
    {
        public List<string>? Entries { get; set; }
    }

    private static ServiceProvider Build(HttpMessageHandler handler, Action<CnetBuilder> configure)
    {
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.None));
        services.AddSingleton<MiddlewareLog>();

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

    private static Update Command(string command, int id) => new()
    {
        Id = id,
        Message = new Message
        {
            Id = id,
            Date = DateTime.UtcNow,
            Chat = new Chat { Id = 100, Type = ChatType.Private },
            From = new User { Id = 100, FirstName = "Test" },
            Text = "/" + command,
        },
    };
}
