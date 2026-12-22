using System.Net;
using System.Text;
using System.Text.Json;
using Cnet.BotApi;
using Cnet.Contracts;
using Cnet.TelegramBot;

namespace Cnet.Tests;

/// <summary>
/// Streaming is part of the transport contract, so an upload no longer forces a caller onto a concrete
/// engine. These tests check the wire shape: parameters as string parts, the file as its own part under
/// the documented field name, and a caller's stream left open.
/// </summary>
public sealed class TransportStreamingTests
{
    private const string Token = "123456:stream-test";

    [Fact]
    public async Task AStreamReachesTheTransportAsItsOwnMultipartPart()
    {
        string? contentType = null;
        string? body = null;
        var engine = new BotClient(Token, new HttpClient(new Stub(async (request, token) =>
        {
            contentType = request.Content!.Headers.ContentType?.MediaType;
            body = await request.Content.ReadAsStringAsync(token);
            return Json("""{"ok":true,"result":{"message_id":5,"date":1,"chat":{"id":7,"type":"private"},"text":"ok"}}""");
        })));

        var parameters = JsonSerializer.SerializeToElement(new Dictionary<string, object> { ["chat_id"] = 7, ["caption"] = "hi" });
        using var content = new MemoryStream("payload"u8.ToArray());

        var result = await ((IBotTransport)engine).SendStreamAsync("sendDocument", "document", parameters, content, "file.bin");

        Assert.Equal(5, result.GetProperty("message_id").GetInt32());
        Assert.Equal("multipart/form-data", contentType);
        Assert.Contains("chat_id", body, StringComparison.Ordinal);
        Assert.Contains("caption", body, StringComparison.Ordinal);
        Assert.Contains("filename=file.bin", (body ?? string.Empty).Replace("\"", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("payload", body, StringComparison.Ordinal);
        Assert.True(content.CanRead, "the caller's stream must be left open");
    }

    [Fact]
    public async Task AFileAlreadyInTheParametersIsRefused()
    {
        var engine = new BotClient(Token, new HttpClient(new Stub((_, _) => Task.FromResult(Json("{}")))));
        var parameters = JsonSerializer.SerializeToElement(new Dictionary<string, object> { ["document"] = "abc" });
        using var content = new MemoryStream([1, 2, 3]);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            ((IBotTransport)engine).SendStreamAsync("sendDocument", "document", parameters, content, "file.bin"));
    }

    [Fact]
    public void TheAdapterCarriesTheStreamingMember()
    {
        var engine = new BotClient(Token, new HttpClient(new Stub((_, _) => Task.FromResult(Json("{}")))));

        Assert.IsAssignableFrom<IBotTransport>(new TelegramBotAdapter(engine));
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };

    private sealed class Stub(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => respond(request, cancellationToken);
    }
}
