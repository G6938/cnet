using Cnet.BotApi;

namespace Cnet.Tests;

/// <summary>
/// Every file-taking method uploads bytes, including the six that used to be refused. The check is on
/// the wire: a multipart body with the file in the part Telegram names, and no leftover placeholder
/// parameter that would tell the server to look for a file it does not have.
/// </summary>
public sealed class UploadCoverageTests
{
    private static MemoryStream Bytes(string content = "file-bytes") => new(System.Text.Encoding.UTF8.GetBytes(content));

    [Fact]
    public async Task AVideoNoteUploadsAsItsOwnPart()
    {
        var handler = RecordingHttpHandler.Serving(("sendVideoNote", "methods/sendVideoNote.json"));
        var client = new BotClient("123:test", new HttpClient(handler));

        await using var note = Bytes();
        await client.SendVideoNoteAsync(100, note, "note.mp4", duration: 7, length: 240);

        var sent = handler.Single("sendVideoNote");
        Assert.Equal("multipart/form-data", sent.ContentType);
        Assert.Contains("name=video_note; filename=note.mp4", sent.Body, StringComparison.Ordinal);
        Assert.Contains("name=duration", sent.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("name=video_note\r\n\r\nnote.mp4", sent.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALivePhotoUploadsBothFilesInOneRequest()
    {
        var handler = RecordingHttpHandler.Serving(("sendLivePhoto", "methods/sendLivePhoto.json"));
        var client = new BotClient("123:test", new HttpClient(handler));

        await using var animation = Bytes("animation");
        await using var still = Bytes("still");
        await client.SendLivePhotoAsync(100, animation, "live.mp4", still, "live.jpg", caption: "hi");

        var sent = handler.Single("sendLivePhoto");
        Assert.Equal("multipart/form-data", sent.ContentType);
        Assert.Contains("name=live_photo; filename=live.mp4", sent.Body, StringComparison.Ordinal);
        Assert.Contains("name=photo; filename=live.jpg", sent.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AChatPhotoUploadsAsMultipart()
    {
        var handler = RecordingHttpHandler.Serving(("setChatPhoto", "methods/setChatPhoto.json"));
        var client = new BotClient("123:test", new HttpClient(handler));

        await using var photo = Bytes();
        await client.SetChatPhotoAsync(100, photo, "chat.png");

        Assert.Contains("name=photo; filename=chat.png", handler.Single("setChatPhoto").Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AStickerSetThumbnailUploadsAsMultipart()
    {
        var handler = RecordingHttpHandler.Serving(("setStickerSetThumbnail", "methods/setStickerSetThumbnail.json"));
        var client = new BotClient("123:test", new HttpClient(handler));

        await using var thumbnail = Bytes();
        await client.SetStickerSetThumbnailAsync("cnet_by_bot", 100, thumbnail, "thumb.webp", "static");

        var body = handler.Single("setStickerSetThumbnail").Body!;
        Assert.Contains("name=thumbnail; filename=thumb.webp", body, StringComparison.Ordinal);
        Assert.Contains("name=format", body, StringComparison.Ordinal);
        Assert.Contains("cnet_by_bot", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AWebhookCertificateUploadsWithTheUrl()
    {
        var handler = RecordingHttpHandler.Serving(("setWebhook", "responses/true.json"));
        var client = new BotClient("123:test", new HttpClient(handler));

        await using var certificate = Bytes("cert");
        await client.SetWebhookAsync("https://bot.example.com/hook", certificate, "cert.pem", secretToken: "s3cret");

        var body = handler.Single("setWebhook").Body!;
        Assert.Contains("name=certificate; filename=cert.pem", body, StringComparison.Ordinal);
        Assert.Contains("https://bot.example.com/hook", body, StringComparison.Ordinal);
        Assert.Contains("s3cret", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnAlbumUploadsEveryItemAsAnAttachment()
    {
        var handler = RecordingHttpHandler.Serving(("sendMediaGroup", "methods/sendMediaGroup.json"));
        var client = new BotClient("123:test", new HttpClient(handler));

        await using var first = Bytes("one");
        await using var second = Bytes("two");
        var media = new[]
        {
            new BotMediaUpload(new BotInputMedia("photo", "placeholder"), first, "one.jpg"),
            new BotMediaUpload(new BotInputMedia("photo", "placeholder") { Caption = "second" }, second, "two.jpg"),
        };

        var messages = await client.SendMediaGroupAsync(100, media);

        Assert.NotEmpty(messages);

        var body = handler.Single("sendMediaGroup").Body!;
        Assert.Contains("attach://file0", body, StringComparison.Ordinal);
        Assert.Contains("attach://file1", body, StringComparison.Ordinal);
        Assert.Contains("name=file0; filename=one.jpg", body, StringComparison.Ordinal);
        Assert.Contains("name=file1; filename=two.jpg", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnAlbumOfOneItemIsRefusedBeforeTheRequest()
    {
        var client = new BotClient("123:test", new HttpClient(RecordingHttpHandler.Serving()));

        var error = await Assert.ThrowsAsync<ArgumentException>(() => client.SendMediaGroupAsync(
            100,
            [new BotMediaUpload(new BotInputMedia("photo", "placeholder"), Bytes(), "one.jpg")]));

        Assert.Contains("between 2 and 10", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AOneShotStreamIsRefusedBecauseARetryReReadsIt()
    {
        var client = new BotClient("123:test", new HttpClient(RecordingHttpHandler.Serving()));

        var error = await Assert.ThrowsAsync<ArgumentException>(() => client.SetChatPhotoAsync(
            100,
            new NonSeekableStream(),
            "chat.png"));

        Assert.Contains("seekable", error.Message, StringComparison.Ordinal);
    }

    private sealed class NonSeekableStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => 0; set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => 0;

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
