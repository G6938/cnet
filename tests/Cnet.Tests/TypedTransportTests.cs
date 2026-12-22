using System.Text.Json;
using Cnet.BotApi;
using Cnet.Contracts;

namespace Cnet.Tests;

/// <summary>
/// The typed surface exists so a caller holding only the transport contract can make real calls: the
/// method name, the JSON body and the result type all come from the schema, not from the caller. The
/// failure this guards against is the one a hand-written wrapper makes — a parameter that never
/// reaches the wire.
/// </summary>
public sealed class TypedTransportTests
{
    [Fact]
    public async Task ATypedCallSendsItsDocumentedMethodAndBody()
    {
        var transport = new RecordingTransport("""{"message_id":11,"date":1700000000,"chat":{"id":100,"type":"private"},"poll":{"id":"p1"}}""");
        var api = new BotTransportApi(transport);

        var poll = await api.SendPollAsync(100, "q?", [new BotInputPollOption { Text = "a" }, new BotInputPollOption { Text = "b" }], is_anonymous: false);

        Assert.Equal("sendPoll", transport.Method);
        Assert.Equal(11, poll.MessageId);

        using var body = JsonDocument.Parse(transport.Body!.Value.GetRawText());
        Assert.Equal(100, body.RootElement.GetProperty("chat_id").GetInt64());
        Assert.Equal("q?", body.RootElement.GetProperty("question").GetString());
        Assert.False(body.RootElement.GetProperty("is_anonymous").GetBoolean());
        Assert.Equal(2, body.RootElement.GetProperty("options").GetArrayLength());
    }

    [Fact]
    public async Task ABooleanResultIsReadWithoutAModel()
    {
        var transport = new RecordingTransport("true");
        var api = new BotTransportApi(transport);

        Assert.True(await api.DeleteStickerFromSetAsync("stickers/file"));
        Assert.Equal("deleteStickerFromSet", transport.Method);
    }

    [Fact]
    public async Task AMethodWithNoResultStaysTypedAndSendsAnEmptyBody()
    {
        var transport = new RecordingTransport("true");
        var api = new BotTransportApi(transport);

        await api.CloseAsync();

        Assert.Equal("close", transport.Method);
        Assert.Equal("{}", transport.Body?.GetRawText());
    }

    [Fact]
    public async Task TheTransportFailureReachesTheCaller()
    {
        var transport = new FailingTransport();
        var api = new BotTransportApi(transport);

        await Assert.ThrowsAsync<HttpRequestException>(() => api.AnswerWidgetQueryAsync("wq"));
    }

    private sealed class RecordingTransport(string result) : IBotTransport
    {
        public string? Method { get; private set; }

        public JsonElement? Body { get; private set; }

        public bool SupportsLocalServer => true;

        public Task<JsonElement> SendRawAsync(string method, JsonElement? parameters = null, CancellationToken cancellationToken = default)
        {
            Method = method;
            Body = parameters;
            return Task.FromResult(JsonDocument.Parse(result).RootElement.Clone());
        }

        public Task<JsonElement> SendStreamAsync(string method, string fileField, JsonElement? parameters, Stream content, string fileName, CancellationToken cancellationToken = default)
            => throw new NotSupportedException("this fake transport does not stream");

        public Task DownloadFileAsync(string filePath, Stream destination, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }

    private sealed class FailingTransport : IBotTransport
    {
        public bool SupportsLocalServer => false;

        public Task<JsonElement> SendRawAsync(string method, JsonElement? parameters = null, CancellationToken cancellationToken = default)
            => throw new HttpRequestException("offline");

        public Task<JsonElement> SendStreamAsync(string method, string fileField, JsonElement? parameters, Stream content, string fileName, CancellationToken cancellationToken = default)
            => throw new HttpRequestException("offline");

        public Task DownloadFileAsync(string filePath, Stream destination, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }
}
