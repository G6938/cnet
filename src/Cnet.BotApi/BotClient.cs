using System.Buffers;
using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Cnet.BotApi;

public sealed partial class BotClient : IBotTransport
{
    private readonly HttpClient _http;
    private readonly string _token;
    private readonly Uri _baseUri;
    private readonly string _methodEndpoint;
    private readonly ConcurrentDictionary<string, Uri> _methodUris = new(StringComparer.Ordinal);

    public BotClient(string token, HttpClient httpClient, Uri? baseUri = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        ArgumentNullException.ThrowIfNull(httpClient);
        if (token.Any(c => !char.IsAsciiDigit(c) && !char.IsAsciiLetter(c) && c is not ':' and not '_' and not '-'))
            throw new ArgumentException("Invalid bot token.", nameof(token));
        _token = token;
        _http = httpClient;
        _baseUri = baseUri ?? new Uri("https://api.telegram.org/");
        if (!_baseUri.IsAbsoluteUri || _baseUri.Scheme is not ("http" or "https") || _baseUri.Query.Length != 0 || _baseUri.Fragment.Length != 0)
            throw new ArgumentException("The API base URI must be an absolute HTTP URI without query or fragment.", nameof(baseUri));

        _methodEndpoint = _baseUri.AbsoluteUri.TrimEnd('/') + "/bot" + token + "/";
    }

    /// <summary>
    /// Parsing a URI is not free and the set of method names is fixed, so each endpoint URI is built
    /// once. This is the single biggest per-call cost the engine had over Telegram.Bot.
    /// </summary>
    /// <summary>A base URI other than api.telegram.org is exactly what a self-hosted server needs.</summary>
    public bool SupportsLocalServer => true;

    private Uri MethodUri(string method)
        => _methodUris.TryGetValue(method, out var uri)
            ? uri
            : _methodUris.GetOrAdd(method, name => new Uri(_methodEndpoint + name));

    public Task<BotUser> GetMeAsync(CancellationToken cancellationToken = default)
        => SendAsync("getMe", new EmptyRequest(), BotJsonContext.Default.EmptyRequest, BotJsonContext.Default.ApiResponseBotUser, cancellationToken);

    public Task<BotMessage> SendMessageAsync(BotChatId chatId, string text, CancellationToken cancellationToken = default)
        => SendMessageAsync(chatId, text, null, cancellationToken);

    public Task<BotMessage> SendMessageAsync(BotChatId chatId, string text, SendMessageOptions? options, CancellationToken cancellationToken = default)
        => SendAsync(
            "sendMessage",
            new SendMessageRequest(chatId, text)
            {
                ParseMode = options?.ParseMode,
                ReplyMarkup = options?.ReplyMarkup,
                ReplyParameters = options?.ReplyParameters,
                LinkPreviewOptions = options?.LinkPreviewOptions,
                DisableNotification = options?.DisableNotification,
                MessageThreadId = options?.MessageThreadId,
            },
            BotJsonContext.Default.SendMessageRequest,
            BotJsonContext.Default.ApiResponseBotMessage,
            cancellationToken);

    public Task<BotUpdate[]> GetUpdatesAsync(int? offset = null, int? timeout = null, CancellationToken cancellationToken = default)
        => SendAsync("getUpdates", new GetUpdatesRequest(offset, timeout, null, null), BotJsonContext.Default.GetUpdatesRequest, BotJsonContext.Default.ApiResponseBotUpdateArray, cancellationToken);

    public Task<BotUpdate[]> GetUpdatesAsync(GetUpdatesOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Limit is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(options));
        if (options.Timeout is < 0) throw new ArgumentOutOfRangeException(nameof(options));
        return SendAsync("getUpdates", new GetUpdatesRequest(options.Offset, options.Timeout, options.Limit, options.AllowedUpdates), BotJsonContext.Default.GetUpdatesRequest, BotJsonContext.Default.ApiResponseBotUpdateArray, cancellationToken);
    }

    private async Task<T> SendAsync<TRequest, T>(string method, TRequest payload, JsonTypeInfo<TRequest> requestType, JsonTypeInfo<ApiResponse<T>> responseType, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, MethodUri(method)) { Content = JsonContent.Create(payload, requestType) };
        return await ReadResponseAsync(request, responseType, token).ConfigureAwait(false);
    }

    private async Task<T> ReadResponseAsync<T>(HttpRequestMessage request, JsonTypeInfo<ApiResponse<T>> responseType, CancellationToken token)
    {
        HttpResponseMessage response;
        try { response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false); }
        catch (HttpRequestException) { throw new HttpRequestException("Telegram Bot API transport failed."); }
        using (response)
        {
            var (buffer, length) = await ReadBodyAsync(response, token).ConfigureAwait(false);
            try
            {
                if (length == 0) throw new InvalidDataException("Empty Telegram response.");

                // JsonElement values in extension data are materialised by the parse, so the pooled
                // buffer is free to go back as soon as Deserialize returns.
                var result = JsonSerializer.Deserialize(buffer.AsSpan(0, length), responseType);
                if (result is null) throw new InvalidDataException("Empty Telegram response.");
                if (!result.Ok) throw new BotApiException(result.ErrorCode, result.Description, result.Parameters?.RetryAfter, result.Parameters?.MigrateToChatId);
                if (!response.IsSuccessStatusCode || result.Result is null) throw new InvalidDataException("Invalid Telegram response.");
                return result.Result;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
    }

    /// <summary>Reads the body into a buffer sized from <c>Content-Length</c> when Telegram sends it.</summary>
    private static async Task<(byte[] Buffer, int Length)> ReadBodyAsync(HttpResponseMessage response, CancellationToken token)
    {
        var expected = response.Content.Headers.ContentLength ?? 0;
        var buffer = ArrayPool<byte>.Shared.Rent(expected is > 0 and < 1_048_576 ? (int)expected : 8_192);
        var length = 0;
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            while (true)
            {
                if (length == buffer.Length)
                {
                    var larger = ArrayPool<byte>.Shared.Rent(buffer.Length * 2);
                    buffer.AsSpan(0, length).CopyTo(larger);
                    ArrayPool<byte>.Shared.Return(buffer);
                    buffer = larger;
                }

                var read = await stream.ReadAsync(buffer.AsMemory(length), token).ConfigureAwait(false);
                if (read == 0)
                {
                    return (buffer, length);
                }

                length += read;
            }
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(buffer);
            throw;
        }
    }
}

public sealed class BotApiException(int errorCode, string? description, int? retryAfter, long? migrateToChatId = null)
    : Exception("Telegram Bot API error " + errorCode)
{
    public int ErrorCode { get; } = errorCode;

    public string? Description { get; } = description;

    /// <summary>Seconds to wait, present on 429 responses.</summary>
    public int? RetryAfter { get; } = retryAfter;

    /// <summary>The new chat id, present when a group was upgraded to a supergroup.</summary>
    public long? MigrateToChatId { get; } = migrateToChatId;
}
internal sealed record EmptyRequest;
internal sealed record SendMessageRequest(BotChatId ChatId, string Text)
{
    public string? ParseMode { get; init; }

    public BotReplyMarkup? ReplyMarkup { get; init; }

    public BotReplyParameters? ReplyParameters { get; init; }

    public BotLinkPreviewOptions? LinkPreviewOptions { get; init; }

    public bool? DisableNotification { get; init; }

    public int? MessageThreadId { get; init; }
}
public sealed record GetUpdatesOptions(int? Offset = null, int? Timeout = null, int? Limit = null, string[]? AllowedUpdates = null);
internal sealed record GetUpdatesRequest(int? Offset, int? Timeout, int? Limit, string[]? AllowedUpdates);
internal sealed record ErrorParameters(int? RetryAfter, long? MigrateToChatId);
internal sealed record ApiResponse<T>(bool Ok, T? Result, int ErrorCode, string? Description, ErrorParameters? Parameters);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(EmptyRequest))]
[JsonSerializable(typeof(SendMessageRequest))]
[JsonSerializable(typeof(BotReplyMarkup))]
[JsonSerializable(typeof(BotInlineKeyboardButton))]
[JsonSerializable(typeof(BotReplyParameters))]
[JsonSerializable(typeof(BotLinkPreviewOptions))]
[JsonSerializable(typeof(SendMessageOptions))]
[JsonSerializable(typeof(GetUpdatesRequest))]
[JsonSerializable(typeof(ApiResponse<BotUser>))]
[JsonSerializable(typeof(ApiResponse<BotMessage>))]
[JsonSerializable(typeof(ApiResponse<BotUpdate[]>))]
internal sealed partial class BotJsonContext : JsonSerializerContext;
