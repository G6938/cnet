using System.Net;
using System.Text;
using Cnet.BotApi;

namespace Cnet.Tests;

public sealed class BotApiWebhookTests
{
    [Fact]
    public async Task SetWebhookSerializesConfigurationAndReadsResponse()
    {
        string? path = null;
        string? body = null;
        var handler = new Stub(async (request, token) =>
        {
            path = request.RequestUri!.AbsolutePath;
            body = await request.Content!.ReadAsStringAsync(token);
            return Json("{\"ok\":true,\"result\":true}");
        });
        var client = new BotClient("123:abc", new HttpClient(handler));
        Assert.True(await client.SetWebhookAsync("https://example.com/hook", "secret", true, ["message"], 10));
        Assert.EndsWith("/setWebhook", path);
        Assert.Contains("\"secret_token\":\"secret\"", body);
        Assert.Contains("\"drop_pending_updates\":true", body);
        Assert.Contains("\"allowed_updates\":[\"message\"]", body);
        Assert.Contains("\"max_connections\":10", body);
    }

    [Fact]
    public async Task DeleteAndInspectWebhookUseExpectedRequests()
    {
        var calls = new List<string>();
        var handler = new Stub((request, _) =>
        {
            calls.Add(request.RequestUri!.AbsolutePath);
            return Task.FromResult(Json(calls.Count == 1 ? "{\"ok\":true,\"result\":true}" :
                "{\"ok\":true,\"result\":{\"url\":\"https://example.com\",\"has_custom_certificate\":false,\"pending_update_count\":2}}"));
        });
        var client = new BotClient("123:abc", new HttpClient(handler));
        Assert.True(await client.DeleteWebhookAsync());
        Assert.Equal(2, (await client.GetWebhookInfoAsync()).PendingUpdateCount);
        Assert.EndsWith("/deleteWebhook", calls[0]);
        Assert.EndsWith("/getWebhookInfo", calls[1]);
    }

    [Fact]
    public async Task DeserializeUpdateReadsMessage()
    {
        await using var body = new MemoryStream(Encoding.UTF8.GetBytes("{\"update_id\":17,\"message\":{\"message_id\":42,\"date\":123,\"chat\":{\"id\":7,\"type\":\"private\"},\"text\":\"hello\"}}"));
        var update = await BotClient.DeserializeUpdateAsync(body);
        Assert.Equal(17, update.UpdateId);
        Assert.Equal("hello", update.Message!.Text);
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    private sealed class Stub(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }
}
