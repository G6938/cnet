using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cnet.BotApi;

public sealed partial class BotClient
{
    public Task<bool> SetWebhookAsync(string url, string? secretToken = null, bool? dropPendingUpdates = null,
        string[]? allowedUpdates = null, int? maxConnections = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        return SendAsync("setWebhook", new SetWebhookRequest(url, secretToken, dropPendingUpdates, allowedUpdates, maxConnections),
            WebhookJsonContext.Default.SetWebhookRequest, WebhookJsonContext.Default.ApiResponseBoolean, cancellationToken);
    }

    public Task<bool> DeleteWebhookAsync(bool? dropPendingUpdates = null, CancellationToken cancellationToken = default)
        => SendAsync("deleteWebhook", new DeleteWebhookRequest(dropPendingUpdates),
            WebhookJsonContext.Default.DeleteWebhookRequest, WebhookJsonContext.Default.ApiResponseBoolean, cancellationToken);

    public Task<BotWebhookInfo> GetWebhookInfoAsync(CancellationToken cancellationToken = default)
        => SendAsync("getWebhookInfo", new EmptyRequest(), WebhookJsonContext.Default.EmptyRequest,
            WebhookJsonContext.Default.ApiResponseBotWebhookInfo, cancellationToken);

    /// <summary>Parses an update from UTF-8 bytes already in memory, such as a webhook body.</summary>
    public static BotUpdate DeserializeUpdate(ReadOnlySpan<byte> utf8Json)
        => JsonSerializer.Deserialize(utf8Json, WebhookJsonContext.Default.BotUpdate)
            ?? throw new JsonException("The update is null.");

    public static async ValueTask<BotUpdate> DeserializeUpdateAsync(Stream body, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        return await JsonSerializer.DeserializeAsync(body, WebhookJsonContext.Default.BotUpdate, cancellationToken).ConfigureAwait(false)
            ?? throw new JsonException("The update is null.");
    }
}

public sealed record BotWebhookInfo(string Url, bool HasCustomCertificate, int PendingUpdateCount,
    string? IpAddress, long? LastErrorDate, string? LastErrorMessage, int? MaxConnections, string[]? AllowedUpdates);
internal sealed record SetWebhookRequest(string Url, string? SecretToken, bool? DropPendingUpdates, string[]? AllowedUpdates, int? MaxConnections)
{
    /// <summary>Placeholder for the multipart part; the upload overload fills the bytes.</summary>
    public string? Certificate { get; init; }

    public string? IpAddress { get; init; }
}
internal sealed record DeleteWebhookRequest(bool? DropPendingUpdates);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(EmptyRequest))]
[JsonSerializable(typeof(SetWebhookRequest))]
[JsonSerializable(typeof(DeleteWebhookRequest))]
[JsonSerializable(typeof(ApiResponse<bool>))]
[JsonSerializable(typeof(ApiResponse<BotWebhookInfo>))]
[JsonSerializable(typeof(BotUpdate))]
internal sealed partial class WebhookJsonContext : JsonSerializerContext;
