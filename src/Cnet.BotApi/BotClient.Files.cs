using System.Net.Http.Headers;
using System.Text.Json.Serialization;

namespace Cnet.BotApi;

public sealed partial class BotClient
{
    public Task<BotFile> GetFileAsync(string fileId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileId);
        return SendAsync("getFile", new GetFileRequest(fileId), FileJsonContext.Default.GetFileRequest, FileJsonContext.Default.ApiResponseBotFile, cancellationToken);
    }

    public async Task<BotMessage> SendDocumentAsync(long chatId, Stream document, string fileName, string? caption = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(chatId.ToString(System.Globalization.CultureInfo.InvariantCulture)), "chat_id");
        if (caption is not null) form.Add(new StringContent(caption), "caption");
        using var content = new StreamContent(new NonDisposingStream(document));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(content, "document", fileName);
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_baseUri.AbsoluteUri.TrimEnd('/') + "/bot" + _token + "/sendDocument")) { Content = form };
        using var response = await SendFileRequestAsync(request, cancellationToken).ConfigureAwait(false);
        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var result = await System.Text.Json.JsonSerializer.DeserializeAsync(body, FileJsonContext.Default.ApiResponseBotMessage, cancellationToken).ConfigureAwait(false);
        if (result is null) throw new InvalidDataException("Empty Telegram response.");
        if (!result.Ok) throw new BotApiException(result.ErrorCode, result.Description, result.Parameters?.RetryAfter);
        if (!response.IsSuccessStatusCode || result.Result is null) throw new InvalidDataException("Invalid Telegram response.");
        return result.Result;
    }

    public async Task DownloadFileAsync(string filePath, Stream destination, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(destination);
        var segments = filePath.Split('/');
        if (segments.Any(s => s.Length == 0 || s is "." or ".." || s.Contains('\\', StringComparison.Ordinal)))
            throw new ArgumentException("Invalid Telegram file path.", nameof(filePath));
        var path = string.Join('/', segments.Select(Uri.EscapeDataString));
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_baseUri.AbsoluteUri.TrimEnd('/') + "/file/bot" + _token + "/" + path));
        using var response = await SendFileRequestAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException("Telegram file download failed.", null, response.StatusCode);
        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await body.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
    }

    private async Task<HttpResponseMessage> SendFileRequestAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try { return await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false); }
        catch (HttpRequestException) { throw new HttpRequestException("Telegram Bot API transport failed."); }
    }

    private sealed class NonDisposingStream(Stream inner) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override int Read(Span<byte> buffer) => inner.Read(buffer);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

public sealed record BotFile(string FileId, string FileUniqueId, long? FileSize, string? FilePath);
internal sealed record GetFileRequest(string FileId);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(GetFileRequest))]
[JsonSerializable(typeof(ApiResponse<BotFile>))]
[JsonSerializable(typeof(ApiResponse<BotMessage>))]
internal sealed partial class FileJsonContext : JsonSerializerContext;
