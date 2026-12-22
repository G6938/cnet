using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cnet.Contracts;

/// <summary>
/// The Bot API documents <c>chat_id</c> as "Integer or String": a numeric id, or <c>@channelusername</c>
/// for a public channel or group. Both forms travel in the same field, so the engine carries them in
/// one type instead of forcing every caller to resolve a username to an id first.
/// </summary>
[JsonConverter(typeof(BotChatIdConverter))]
public readonly struct BotChatId : IEquatable<BotChatId>
{
    private readonly long _id;

    private readonly string? _target;

    public BotChatId(long id)
    {
        _id = id;
        _target = null;
    }

    public BotChatId(string target)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(target);

        if (long.TryParse(target, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            _id = parsed;
            _target = null;
        }
        else
        {
            _id = 0;
            _target = target;
        }
    }

    /// <summary>True when the chat is addressed by id rather than by username.</summary>
    public bool IsNumeric => _target is null;

    /// <summary>The numeric id. Throws for a username target, which deliberately has no id.</summary>
    public long Id => _target is null
        ? _id
        : throw new InvalidOperationException($"'{_target}' is a username, not a numeric chat id.");

    /// <summary>The <c>@username</c> target, or <c>null</c> for a numeric id.</summary>
    public string? Username => _target;

    public static implicit operator BotChatId(long id) => new(id);

    public static implicit operator BotChatId(string target) => new(target);

    public bool Equals(BotChatId other) => _id == other._id && string.Equals(_target, other._target, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is BotChatId other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(_id, _target);

    public override string ToString() => _target ?? _id.ToString(CultureInfo.InvariantCulture);

    public static bool operator ==(BotChatId left, BotChatId right) => left.Equals(right);

    public static bool operator !=(BotChatId left, BotChatId right) => !left.Equals(right);
}

/// <summary>Writes a numeric id as a number and a username as a string, which is what Telegram expects.</summary>
public sealed class BotChatIdConverter : JsonConverter<BotChatId>
{
    public override BotChatId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => reader.TokenType switch
        {
            JsonTokenType.Number => new BotChatId(reader.GetInt64()),
            JsonTokenType.String => new BotChatId(reader.GetString()!),
            _ => throw new JsonException($"A chat id must be a number or a string, got {reader.TokenType}."),
        };

    public override void Write(Utf8JsonWriter writer, BotChatId value, JsonSerializerOptions options)
    {
        if (value.Username is { } target)
        {
            writer.WriteStringValue(target);
        }
        else
        {
            writer.WriteNumberValue(value.Id);
        }
    }
}
