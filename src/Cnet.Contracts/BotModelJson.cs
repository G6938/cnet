#nullable enable

using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cnet.Contracts;

/// <summary>
/// One source-generated context for the contract models themselves, so a caller can move between
/// <see cref="BotMessage"/> and its JSON without reflection — including the fields a message only
/// carries in <see cref="BotMessage.AdditionalData"/>.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(BotUpdate))]
[JsonSerializable(typeof(BotMessage))]
[JsonSerializable(typeof(BotChat))]
[JsonSerializable(typeof(BotUser))]
[JsonSerializable(typeof(BotCallbackQuery))]
[JsonSerializable(typeof(BotChatId))]
public sealed partial class BotModelJsonContext : JsonSerializerContext;
