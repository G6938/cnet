using System.Net;
using System.Text;
using Cnet.BotApi;

namespace Cnet.Tests;

public sealed class BotApiFileTests
{
    [Fact]
    public async Task UploadStreamsMultipartAndLeavesInputOpen()
    {
        using var source = new MemoryStream(Encoding.UTF8.GetBytes("file-data"));
        var handler = new Handler(async (request, token) =>
        {
            Assert.EndsWith("/bot123:abc/sendDocument", request.RequestUri!.AbsolutePath, StringComparison.Ordinal);
            var body = await request.Content!.ReadAsStringAsync(token);
            Assert.Contains("file-data", body, StringComparison.Ordinal);
            Assert.Contains("document", body, StringComparison.Ordinal);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"ok\":true,\"result\":{\"message_id\":42,\"date\":123,\"chat\":{\"id\":7,\"type\":\"private\"}}}") };
        });
        var client = new BotClient("123:abc", new HttpClient(handler));
        Assert.Equal(42, (await client.SendDocumentAsync(7, source, "x.txt")).MessageId);
        Assert.True(source.CanRead);
    }

    [Fact]
    public async Task DownloadStreamsToCallerAndRejectsTraversal()
    {
        var handler = new Handler((request, _) =>
        {
            Assert.EndsWith("/file/bot123:abc/documents/a.txt", request.RequestUri!.AbsolutePath, StringComparison.Ordinal);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("contents") });
        });
        var client = new BotClient("123:abc", new HttpClient(handler));
        using var destination = new MemoryStream();
        await client.DownloadFileAsync("documents/a.txt", destination);
        Assert.Equal("contents", Encoding.UTF8.GetString(destination.ToArray()));
        await Assert.ThrowsAsync<ArgumentException>(() => client.DownloadFileAsync("../secret", destination));
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }
}
