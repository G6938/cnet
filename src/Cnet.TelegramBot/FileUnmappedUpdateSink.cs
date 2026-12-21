using System.Text;
using System.Text.Json;
using Cnet.BotApi;

namespace Cnet.TelegramBot;

/// <summary>
/// Keeps skipped updates as JSON lines on disk, so "register a sink" is a path rather than a class.
/// Each line is the documented kind and its payload exactly as Telegram sent it, which is enough to
/// replay the update once a mapping exists.
/// </summary>
public sealed class FileUnmappedUpdateSink : IUnmappedUpdateSink, IDisposable
{
    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public FileUnmappedUpdateSink(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = path;
    }

    public async ValueTask WriteAsync(BotUpdate update, string kind, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);

        var line = BuildLine(update, kind);

        // One writer at a time keeps a line whole even when a poll is delivered concurrently.
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(_path));
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            await File.AppendAllTextAsync(_path, line + "\n", Encoding.UTF8, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string BuildLine(BotUpdate update, string kind)
    {
        var payload = update.AdditionalData is { } data && data.TryGetValue(kind, out var value)
            ? value
            : (JsonElement?)null;

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("update_id", update.UpdateId);
            writer.WriteString("kind", kind);

            writer.WritePropertyName("payload");
            if (payload is { } element)
            {
                element.WriteTo(writer);
            }
            else
            {
                writer.WriteNullValue();
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    public void Dispose() => _gate.Dispose();
}