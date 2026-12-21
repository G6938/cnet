using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Cnet.BotApi;

public sealed partial class BotClient
{
    private readonly HttpClient _http;
    private readonly string _token;
    private readonly Uri _baseUri;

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
    }

    public Task<BotUser> GetMeAsync(CancellationToken cancellationToken = default)
        => SendAsync("getMe", new EmptyRequest(), BotJsonContext.Default.EmptyRequest, BotJsonContext.Default.ApiResponseBotUser, cancellationToken);

    public Task<BotMessage> SendMessageAsync(long chatId, string text, CancellationToken cancellationToken = default)
        => SendAsync("sendMessage", new SendMessageRequest(chatId, text), BotJsonContext.Default.SendMessageRequest, BotJsonContext.Default.ApiResponseBotMessage, cancellationToken);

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
        var uri = new Uri(_baseUri.AbsoluteUri.TrimEnd('/') + "/bot" + _token + "/" + method);
        using var request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = JsonContent.Create(payload, requestType) };
        HttpResponseMessage response;
        try { response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false); }
        catch (HttpRequestException) { throw new HttpRequestException("Telegram Bot API transport failed."); }
        using (response)
        {
            await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            var result = await JsonSerializer.DeserializeAsync(stream, responseType, token).ConfigureAwait(false);
            if (result is null) throw new InvalidDataException("Empty Telegram response.");
            if (!result.Ok) throw new BotApiException(result.ErrorCode, result.Description, result.Parameters?.RetryAfter);
            if (!response.IsSuccessStatusCode || result.Result is null) throw new InvalidDataException("Invalid Telegram response.");
            return result.Result;
        }
    }
}

public sealed class BotApiException(int errorCode, string? description, int? retryAfter) : Exception("Telegram Bot API error " + errorCode)
{
    public int ErrorCode { get; } = errorCode;
    public string? Description { get; } = description;
    public int? RetryAfter { get; } = retryAfter;
}

public sealed record BotUser(long Id, bool IsBot, string FirstName, string? Username);
public sealed record BotChat(long Id, string Type);
public sealed class BotMessage
{
    public int MessageId { get; set; }
    public long Date { get; set; }
    public BotChat Chat { get; set; } = null!;
    public string? Text { get; set; }
    public BotUser? From { get; set; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalData { get; set; }
}
public sealed class BotUpdate
{
    public int UpdateId { get; set; }
    public BotMessage? Message { get; set; }
    public BotMessage? EditedMessage { get; set; }
    public BotCallbackQuery? CallbackQuery { get; set; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalData { get; set; }
}
public sealed record BotCallbackQuery(string Id, BotUser From, string ChatInstance, string? Data, BotMessage? Message);
internal sealed record EmptyRequest;
internal sealed record SendMessageRequest(long ChatId, string Text);
public sealed record GetUpdatesOptions(int? Offset = null, int? Timeout = null, int? Limit = null, string[]? AllowedUpdates = null);
internal sealed record GetUpdatesRequest(int? Offset, int? Timeout, int? Limit, string[]? AllowedUpdates);
internal sealed record ErrorParameters(int? RetryAfter);
internal sealed record ApiResponse<T>(bool Ok, T? Result, int ErrorCode, string? Description, ErrorParameters? Parameters);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(EmptyRequest))]
[JsonSerializable(typeof(SendMessageRequest))]
[JsonSerializable(typeof(GetUpdatesRequest))]
[JsonSerializable(typeof(ApiResponse<BotUser>))]
[JsonSerializable(typeof(ApiResponse<BotMessage>))]
[JsonSerializable(typeof(ApiResponse<BotUpdate[]>))]
internal sealed partial class BotJsonContext : JsonSerializerContext;
