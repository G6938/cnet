using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Cnet.AspNetCore;
using Cnet.DependencyInjection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Cnet.Tests;

/// <summary>
/// The runtime against a real HTTP Bot API on loopback, not a stubbed client: long polling and the
/// webhook endpoint both drive a handler and put the reply on the wire. This is the closest thing to a
/// live bot the suite can do without a token, and it exercises the pieces a fake client skips —
/// request URIs, threading, the update queue and the processor.
/// </summary>
public sealed class LocalBotApiTests
{
    private const string Token = "123456:local-test";

    [Fact]
    public async Task LongPollingDeliversAnUpdateAndSendsTheReply()
    {
        await using var botApi = await FakeBotApi.StartAsync(
            """
            [{"update_id":1,"message":{"message_id":1,"date":1,"chat":{"id":7,"type":"private","first_name":"A"},"from":{"id":7,"is_bot":false,"first_name":"A"},"text":"hello bot"}}]
            """);

        var handled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddCnet(options =>
        {
            options.BotToken = Token;
            options.ApiBaseUrl = botApi.BaseUri.AbsoluteUri;
            options.WorkerConcurrency = 1;
        })
        .OnMessage(context =>
        {
            handled.TrySetResult();
            return context.ReplyAsync("hello from polling");
        })
        .UsePolling();

        using var host = builder.Build();
        await host.StartAsync();
        try
        {
            await handled.Task.WaitAsync(TimeSpan.FromSeconds(20));
            await botApi.WaitForReplyAsync(TimeSpan.FromSeconds(20));

            var send = Assert.Single(botApi.Calls, call => call.Method == "sendMessage");
            Assert.Contains("\"chat_id\":7", send.Body, StringComparison.Ordinal);
            Assert.Contains("hello from polling", send.Body, StringComparison.Ordinal);
        }
        finally
        {
            await host.StopAsync();
        }
    }

    [Fact]
    public async Task TheWebhookEndpointDeliversAnUpdateAndSendsTheReply()
    {
        await using var botApi = await FakeBotApi.StartAsync("[]");
        var handled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddCnet(options =>
        {
            options.BotToken = Token;
            options.ApiBaseUrl = botApi.BaseUri.AbsoluteUri;
            options.WorkerConcurrency = 1;
        })
        .OnMessage(context =>
        {
            handled.TrySetResult();
            return context.ReplyAsync("hello from webhook");
        });
        builder.Services.AddCnetWebhook(options =>
        {
            options.SecretToken = "local-secret";
            options.Path = "/telegram";
            options.AutoRegister = false;
        });

        await using var app = builder.Build();
        app.MapCnetWebhook();
        await app.StartAsync();

        try
        {
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            using var http = new HttpClient();
            using var content = new StringContent(
                """{"update_id":9,"message":{"message_id":2,"date":2,"chat":{"id":8,"type":"private","first_name":"B"},"from":{"id":8,"is_bot":false,"first_name":"B"},"text":"hello bot"}}""",
                Encoding.UTF8,
                "application/json");
            http.DefaultRequestHeaders.Add("X-Telegram-Bot-Api-Secret-Token", "local-secret");

            var response = await http.PostAsync(new Uri(new Uri(address), "/telegram"), content);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            await handled.Task.WaitAsync(TimeSpan.FromSeconds(20));
            await botApi.WaitForReplyAsync(TimeSpan.FromSeconds(20));

            Assert.Contains("\"chat_id\":8", Assert.Single(botApi.Calls, call => call.Method == "sendMessage").Body, StringComparison.Ordinal);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    /// <summary>A minimal Bot API: <c>getUpdates</c> serves one batch, everything else is recorded.</summary>
    private sealed class FakeBotApi : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly string _updates;
        private int _polls;
        private volatile bool _replied;

        private FakeBotApi(WebApplication app, string updates, Uri baseUri)
        {
            _app = app;
            _updates = updates;
            BaseUri = baseUri;
        }

        public Uri BaseUri { get; }

        public ConcurrentQueue<(string Method, string Body)> Calls { get; } = new();

        public static async Task<FakeBotApi> StartAsync(string updatesJson)
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");

            FakeBotApi? instance = null;
            var app = builder.Build();
            app.Run(async context =>
            {
                var method = context.Request.Path.Value!.Split('/').Last();
                using var reader = new StreamReader(context.Request.Body);
                var body = await reader.ReadToEndAsync();

                context.Response.ContentType = "application/json";
                if (method == "getUpdates")
                {
                    var first = Interlocked.Increment(ref instance!._polls) == 1;
                    await context.Response.WriteAsync($$"""{"ok":true,"result":{{(first ? instance._updates : "[]")}}}""");
                    return;
                }

                instance!.Calls.Enqueue((method, body));
                if (method == "sendMessage")
                {
                    instance._replied = true;
                }

                await context.Response.WriteAsync("""{"ok":true,"result":{"message_id":99,"date":3,"chat":{"id":1,"type":"private"},"text":"ok"}}""");
            });

            await app.StartAsync();
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            instance = new FakeBotApi(app, updatesJson, new Uri(address));
            return instance;
        }

        public async Task WaitForReplyAsync(TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (!_replied && DateTime.UtcNow < deadline)
            {
                await Task.Delay(25);
            }

            Assert.True(_replied, "the bot never sent its reply to the local Bot API");
        }

        public async ValueTask DisposeAsync() => await _app.DisposeAsync();
    }
}
