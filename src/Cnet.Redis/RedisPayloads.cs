using System.Text.Json;
using Telegram.Bot;
using Telegram.Bot.Types;

namespace Cnet.Redis;

/// <summary>
/// Versioned envelopes for everything cnet puts in Redis.
///
/// The 1.8 payload was a bare <c>Update</c>, so a runtime that changes its model could not tell an old
/// payload from a new one. Every value is now written as <c>{"v":1,"u":{…}}</c> and read both ways:
/// an envelope is unwrapped, a bare payload is accepted as version 0. Writes only ever produce the
/// current version, so an upgrade is dual-read and single-write, and no key has to be flushed.
/// </summary>
public static class RedisPayloads
{
    /// <summary>The version this build writes. Readers accept every version they know, envelopes or not.</summary>
    public const int CurrentVersion = 1;

    private const string UpdateEnvelopePrefix = "{\"v\":";
    private const string UpdateValueProperty = "u";
    private const string MessageValueProperty = "m";

    public static string WriteUpdate(Update update)
    {
        ArgumentNullException.ThrowIfNull(update);
        return UpdateEnvelopePrefix + CurrentVersion + ",\"" + UpdateValueProperty + "\":"
            + JsonSerializer.Serialize(update, JsonBotSerializerContext.Default.Update) + "}";
    }

    public static string WriteMessage(Message message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return UpdateEnvelopePrefix + CurrentVersion + ",\"" + MessageValueProperty + "\":"
            + JsonSerializer.Serialize(message, JsonBotSerializerContext.Default.Message) + "}";
    }

    /// <summary>Reads an update from either an envelope or a pre-1.8 bare payload.</summary>
    /// <param name="legacy">True when the payload predates the envelope, so a migration can be counted.</param>
    public static bool TryReadUpdate(string payload, out Update? update, out bool legacy)
    {
        update = null;
        legacy = false;

        if (string.IsNullOrEmpty(payload))
        {
            return false;
        }

        if (!payload.StartsWith(UpdateEnvelopePrefix, StringComparison.Ordinal))
        {
            legacy = true;
            return TryDeserialize(payload, JsonBotSerializerContext.Default.Update, out update);
        }

        return TryUnwrap(payload, UpdateValueProperty, JsonBotSerializerContext.Default.Update, out update);
    }

    /// <summary>Reads an album message from either an envelope or a pre-1.8 bare payload.</summary>
    public static bool TryReadMessage(string payload, out Message? message, bool legacyIsMessage = true)
    {
        message = null;

        if (string.IsNullOrEmpty(payload))
        {
            return false;
        }

        if (!payload.StartsWith(UpdateEnvelopePrefix, StringComparison.Ordinal))
        {
            return legacyIsMessage && TryDeserialize(payload, JsonBotSerializerContext.Default.Message, out message);
        }

        return TryUnwrap(payload, MessageValueProperty, JsonBotSerializerContext.Default.Message, out message);
    }

    /// <summary>The version an envelope declares, or 0 for a payload written before versioning.</summary>
    public static int VersionOf(string payload)
    {
        if (string.IsNullOrEmpty(payload) || !payload.StartsWith(UpdateEnvelopePrefix, StringComparison.Ordinal))
        {
            return 0;
        }

        try
        {
            using var document = JsonDocument.Parse(payload);
            return document.RootElement.TryGetProperty("v", out var version) && version.TryGetInt32(out var value)
                ? value
                : 0;
        }
        catch (JsonException)
        {
            return 0;
        }
    }

    private static bool TryUnwrap<T>(
        string payload,
        string property,
        System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo,
        out T? value)
    {
        value = default;

        try
        {
            using var document = JsonDocument.Parse(payload);
            if (!document.RootElement.TryGetProperty(property, out var inner) || inner.ValueKind is JsonValueKind.Null)
            {
                return false;
            }

            // A newer version than this build understands is read best-effort: the fields this build
            // knows about bind, and everything else is visible to the caller rather than lost.
            value = JsonSerializer.Deserialize(inner.GetRawText(), typeInfo);
            return value is not null;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryDeserialize<T>(
        string payload,
        System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo,
        out T? value)
    {
        try
        {
            value = JsonSerializer.Deserialize(payload, typeInfo);
            return value is not null;
        }
        catch (JsonException)
        {
            value = default;
            return false;
        }
    }
}
