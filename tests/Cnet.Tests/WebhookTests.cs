using System.Net;
using System.Text;
using System.Text.Json;
using Cnet.AspNetCore;
using Cnet.DependencyInjection;
using Cnet.Pipeline;
using Cnet.Testing;
using Cnet.Throttling;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Telegram.Bot;
using Telegram.Bot.Requests;
using Telegram.Bot.Types;

namespace Cnet.Tests;

public sealed class WebhookTests
{
    private const string Secret = "super-secret-token";
    private const string HeaderName = "X-Telegram-Bot-Api-Secret-Token";

    [Fact]
    public async Task RejectsMissingAndWrongSecret()
    {
        var channel = new RecordingChannel();
        await using var app = await WebhookApp.StartAsync(channel);

        using var client = app.CreateClient();

        var missing = await client.PostAsync("/telegram/webhook", JsonContent(Update(1)));
        Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);

        using var request = new HttpRequestMessage(HttpMethod.Post, "/telegram/webhook")
        {
            Content = JsonContent(Update(2)),
        };
        request.Headers.Add(HeaderName, "wrong");
        var wrong = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);

        Assert.Empty(channel.Updates);
    }

    [Fact]
    public async Task EnqueuesValidUpdateWithMatchingSecret()
    {
        var channel = new RecordingChannel();
        await using var app = await WebhookApp.StartAsync(channel);

        using var client = app.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/telegram/webhook")
        {
            Content = JsonContent(Update(42)),
        };
        request.Headers.Add(HeaderName, Secret);

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var update = Assert.Single(channel.Updates);
        Assert.Equal(42, update.Id);
    }

    [Fact]
    public async Task RejectsMalformedPayload()
    {
        var channel = new RecordingChannel();
        await using var app = await WebhookApp.StartAsync(channel);

        using var client = app.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/telegram/webhook")
        {
            Content = new StringContent("{not-json", Encoding.UTF8, "application/json"),
        };
        request.Headers.Add(HeaderName, Secret);

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(channel.Updates);
    }

    [Fact]
    public async Task ReturnsServiceUnavailableWhenEnqueueFails()
    {
        var channel = new RecordingChannel { ThrowOnEnqueue = true };
        await using var app = await WebhookApp.StartAsync(channel);

        using var client = app.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/telegram/webhook")
        {
            Content = JsonContent(Update(7)),
        };
        request.Headers.Add(HeaderName, Secret);

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task RegistrationServiceStopsQuicklyOnCancellation()
    {
        var bot = new FakeBotClient
        {
            Responder = request => request is SetWebhookRequest
                ? throw new HttpRequestException("down")
                : null,
        };
        var client = new CnetClient(
            bot,
            new NoopThrottle(),
            Options.Create(new CnetOptions { MaxSendAttempts = 1, EnableOutboundThrottle = false }));
        var service = new WebhookRegistrationService(
            client,
            Options.Create(new CnetWebhookOptions
            {
                AutoRegister = true,
                PublicUrl = "https://example.com",
                SecretToken = Secret,
            }),
            Options.Create(new CnetOptions()),
            NullLogger<WebhookRegistrationService>.Instance);

        await service.StartAsync(CancellationToken.None);
        await Task.Delay(50);
        var started = Environment.TickCount64;
        await service.StopAsync(CancellationToken.None);

        Assert.True(Environment.TickCount64 - started < 2000);
    }

    private static Update Update(int id)
        => new()
        {
            Id = id,
            Message = TestMessages.Text("hello", chatId: 1, messageId: id, userId: 1),
        };

    private static StringContent JsonContent(Update update)
        => new(JsonSerializer.Serialize(update, JsonBotSerializerContext.Default.Update), Encoding.UTF8, "application/json");

    private sealed class RecordingChannel : IUpdateChannel
    {
        public List<Update> Updates { get; } = [];

        public bool ThrowOnEnqueue { get; set; }

        public ValueTask EnqueueAsync(Update update, CancellationToken cancellationToken)
        {
            if (ThrowOnEnqueue)
            {
                throw new InvalidOperationException("queue unavailable");
            }

            Updates.Add(update);
            return ValueTask.CompletedTask;
        }

        public ValueTask<UpdateLease?> DequeueAsync(CancellationToken cancellationToken)
            => ValueTask.FromResult<UpdateLease?>(null);

        public void Complete()
        {
        }
    }

    private sealed class NoopThrottle : IOutboundThrottle
    {
        public Task WaitAsync(long chatId, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class WebhookApp : IAsyncDisposable
    {
        private readonly IHost _host;

        private WebhookApp(IHost host) => _host = host;

        public static async Task<WebhookApp> StartAsync(IUpdateChannel channel)
        {
            var host = new HostBuilder()
                .ConfigureWebHost(webBuilder =>
                {
                    webBuilder.UseTestServer();
                    webBuilder.ConfigureServices(services =>
                    {
                        services.AddLogging();
                        services.AddRouting();
                        services.AddCnet(options => options.BotToken = "123456:test-token");
                        services.RemoveAll<ITelegramBotClient>();
                        services.AddSingleton<ITelegramBotClient>(new FakeBotClient());
                        services.RemoveAll<IUpdateChannel>();
                        services.AddSingleton(channel);
                        services.AddCnetWebhook(options =>
                        {
                            options.SecretToken = Secret;
                            options.AutoRegister = false;
                        });
                    });
                    webBuilder.Configure(app =>
                    {
                        app.UseRouting();
                        app.UseEndpoints(endpoints => endpoints.MapCnetWebhook());
                    });
                })
                .Build();

            await host.StartAsync();
            return new WebhookApp(host);
        }

        public HttpClient CreateClient() => _host.GetTestClient();

        public async ValueTask DisposeAsync()
        {
            await _host.StopAsync();
            _host.Dispose();
        }
    }
}
