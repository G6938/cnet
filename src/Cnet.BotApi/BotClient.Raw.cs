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

        // A method with no parameters still needs an empty object on the wire: an undefined
        // JsonElement cannot be written, and Telegram reads a zero-length body as malformed.
        return SendRawCoreAsync(method, parameters ?? EmptyParameters, cancellationToken);
    }

    /// <summary>
    /// The same raw path with a file attached, for the transport contract. The parameters stay a JSON
    /// object; the file becomes the multipart part named <paramref name="fileField"/>.
    /// </summary>
    public async Task<JsonElement> SendStreamAsync(
        string method,
        string fileField,
        JsonElement? parameters,
        Stream content,
        string fileName,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileField);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        RequireUpload(content, nameof(content));

        var body = parameters is { ValueKind: JsonValueKind.Object } provided ? provided : EmptyParameters;
        if (body.TryGetProperty(fileField, out _))
        {
            throw new ArgumentException(
                $"The parameters already carry '{fileField}'; the attached file would be sent twice.", nameof(parameters));
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, MethodUri(method))
        {
            Content = BuildMultipart(body, content, fileField, fileName),
        };

        return await ReadResponseAsync(request, RawJsonContext.Default.ApiResponseJsonElement, cancellationToken).ConfigureAwait(false);
    }

    private static readonly JsonElement EmptyParameters = JsonDocument.Parse("{}").RootElement.Clone();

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
