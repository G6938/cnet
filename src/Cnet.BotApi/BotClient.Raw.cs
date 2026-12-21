using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cnet.BotApi;

/// <summary>
/// The escape hatch. Every documented method has a typed wrapper, but a Bot API release can add a
/// field or a method before this engine learns about it, and a caller holding an exact parameter
/// object should not be blocked. The call goes on the wire as written and the result comes back as
/// parsed JSON.
/// </summary>
public sealed partial class BotClient
{
    public Task<JsonElement> SendRawAsync(
        string method,
        JsonElement? parameters = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        if (method.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '_'))
        {
            throw new ArgumentException("A Bot API method name is letters, digits and underscores.", nameof(method));
        }

        return SendRawCoreAsync(method, parameters ?? default, cancellationToken);
    }

    private Task<JsonElement> SendRawCoreAsync(string method, JsonElement parameters, CancellationToken cancellationToken)
        => SendAsync(
            method,
            parameters,
            RawJsonContext.Default.JsonElement,
            RawJsonContext.Default.ApiResponseJsonElement,
            cancellationToken);
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(JsonElement))]
[JsonSerializable(typeof(ApiResponse<JsonElement>))]
internal sealed partial class RawJsonContext : JsonSerializerContext;
