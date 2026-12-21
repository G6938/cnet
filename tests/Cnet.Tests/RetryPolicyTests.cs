using System.Net;
using System.Text;
using Cnet;
using Cnet.Throttling;
using Microsoft.Extensions.Options;
using Telegram.Bot;
using Telegram.Bot.Exceptions;

namespace Cnet.Tests;

/// <summary>
/// One rate-limited send must cost one retry policy, not two. These tests count real HTTP requests
/// issued through <see cref="TelegramBotClient"/> against a stub transport.
/// </summary>
public sealed class RetryPolicyTests
{
    [Fact]
    public async Task A429SendCostsMaxSendAttemptsRequestsNotTheirProduct()
    {
        var handler = new TooManyRequestsHandler();
        var client = CreateClient(handler, retry429InTransport: false);

        await Assert.ThrowsAsync<ApiRequestException>(() => client.SendTextAsync(1, "hello"));

        Assert.Equal(3, handler.Requests);
    }

    [Fact]
    public async Task EnablingTransportRetryMultipliesRequestsAsDocumented()
    {
        var handler = new TooManyRequestsHandler();
        var client = CreateClient(handler, retry429InTransport: true);

        await Assert.ThrowsAsync<ApiRequestException>(() => client.SendTextAsync(1, "hello"));

        Assert.Equal(9, handler.Requests);
    }

    [Fact]
    public async Task TransportOptionsDisableTelegramBotRetryByDefault()
    {
        var options = TelegramClientOptionsFactory.Create(new CnetOptions { BotToken = "123456:test" });

        Assert.Equal(1, options.RetryCount);
        Assert.Equal(0, options.RetryThreshold);

        var optedIn = TelegramClientOptionsFactory.Create(new CnetOptions
        {
            BotToken = "123456:test",
            Retry429InTransport = true,
        });

        Assert.True(optedIn.RetryCount > 1);
        Assert.True(optedIn.RetryThreshold > 0);
    }

    private static CnetClient CreateClient(TooManyRequestsHandler handler, bool retry429InTransport)
    {
        var options = new CnetOptions
        {
            BotToken = "123456:test-token",
            MaxSendAttempts = 3,
            EnableOutboundThrottle = false,
            Retry429InTransport = retry429InTransport,
        };

        var transport = new TelegramBotClient(
            TelegramClientOptionsFactory.Create(options),
            new HttpClient(handler));

        return new CnetClient(transport, new NoopThrottle(), Options.Create(options));
    }

    private sealed class NoopThrottle : IOutboundThrottle
    {
        public Task WaitAsync(long chatId, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class TooManyRequestsHandler : HttpMessageHandler
    {
        private const string Body = """
            {"ok":false,"error_code":429,"description":"Too Many Requests: retry after 0","parameters":{"retry_after":0}}
            """;

        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                Content = new StringContent(Body, Encoding.UTF8, "application/json"),
            });
        }
    }
}
