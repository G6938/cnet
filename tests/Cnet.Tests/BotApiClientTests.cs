using System.Net;
using System.Text;
using Cnet.BotApi;

namespace Cnet.Tests;

public sealed class BotApiClientTests
{
    [Fact]
    public async Task PollingOptionsAndUnknownUpdateFieldsArePreserved()
    {
        string? body = null;
        var client = new BotClient("123:abc", new HttpClient(new Stub(async (request, token) =>
        {
            body = await request.Content!.ReadAsStringAsync(token);
            return Json(HttpStatusCode.OK, "{\"ok\":true,\"result\":[{\"update_id\":42,\"poll\":{\"id\":\"p\"}}]}");
        })));
        var updates = await client.GetUpdatesAsync(new GetUpdatesOptions(12, 5, 25, ["poll"]));
        Assert.Contains("\"allowed_updates\":[\"poll\"]", body);
        Assert.Equal("p", updates[0].AdditionalData!["poll"].GetProperty("id").GetString());
    }
    [Fact]
    public async Task SendsJsonToConfiguredEndpointAndReadsResponse()
    {
        string? path = null;
        string? body = null;
        var handler = new Stub(async (request, token) =>
        {
            path = request.RequestUri!.AbsolutePath;
            body = await request.Content!.ReadAsStringAsync(token);
            return Json(HttpStatusCode.OK, "{\"ok\":true,\"result\":{\"message_id\":42,\"date\":123,\"chat\":{\"id\":7,\"type\":\"private\"},\"text\":\"hi\"}}");
        });
        var client = new BotClient("123:abc", new HttpClient(handler), new Uri("http://localhost:8081/custom/"));
        var message = await client.SendMessageAsync(7, "hi");
        Assert.Equal("/custom/bot123:abc/sendMessage", path);
        Assert.Equal("{\"chat_id\":7,\"text\":\"hi\"}", body);
        Assert.Equal(42, message.MessageId);
    }

    [Fact]
    public async Task ReportsRateLimitWithoutRetry()
    {
        var count = 0;
        var handler = new Stub((_, _) =>
        {
            count++;
            return Task.FromResult(Json(HttpStatusCode.TooManyRequests, "{\"ok\":false,\"error_code\":429,\"description\":\"slow\",\"parameters\":{\"retry_after\":3}}"));
        });
        var client = new BotClient("123:abc", new HttpClient(handler));
        var error = await Assert.ThrowsAsync<BotApiException>(() => client.SendMessageAsync(7, "hi"));
        Assert.Equal(429, error.ErrorCode);
        Assert.Equal(3, error.RetryAfter);
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task CancellationIsPropagated()
    {
        var handler = new Stub(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return Json(HttpStatusCode.OK, "{}");
        });
        var client = new BotClient("123:abc", new HttpClient(handler));
        using var cancellation = new CancellationTokenSource();
        var pending = client.GetMeAsync(cancellation.Token);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body)
        => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class Stub(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => send(request, cancellationToken);
    }
}
