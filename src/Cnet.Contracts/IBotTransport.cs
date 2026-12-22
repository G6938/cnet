#nullable enable

using System.Text.Json;

namespace Cnet.Contracts;

/// <summary>
/// What every transport has to offer the rest of cnet: send one documented Bot API method whose
/// parameters are already a JSON object, fetch a file by <c>file_path</c>, and say whether it can be
/// pointed at a local Bot API server. The typed methods are a convenience laid over this, so anything
/// that can speak the wire protocol — the cnet engine, a proxy, a recording — can carry a bot.
/// </summary>
public interface IBotTransport
{
    /// <summary>
    /// Sends <paramref name="method"/> with <paramref name="parameters"/> as its body and returns the
    /// parsed <c>result</c> object, or throws when Telegram answers <c>ok: false</c>.
    /// </summary>
    Task<JsonElement> SendRawAsync(string method, JsonElement? parameters = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends <paramref name="method"/> with a file attached: <paramref name="parameters"/> go as string
    /// parts, <paramref name="content"/> as the multipart part named <paramref name="fileField"/>.
    /// A transport that cannot stream must throw <see cref="NotSupportedException"/> rather than send a
    /// body without the file.
    /// </summary>
    Task<JsonElement> SendStreamAsync(
        string method,
        string fileField,
        JsonElement? parameters,
        Stream content,
        string fileName,
        CancellationToken cancellationToken = default);

    /// <summary>Streams <paramref name="filePath"/> from the Bot API file endpoint into <paramref name="destination"/>.</summary>
    Task DownloadFileAsync(string filePath, Stream destination, CancellationToken cancellationToken = default);

    /// <summary>True when the transport can be pointed at a self-hosted Bot API server.</summary>
    bool SupportsLocalServer { get; }
}
