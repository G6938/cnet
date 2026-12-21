using System.Text.Json.Serialization;

namespace Cnet.BotApi;

/// <summary>
/// The rest of the messaging surface a broadcast-shaped bot needs: editing just the keyboard, and
/// sending an album in one call. Media is referenced by <c>file_id</c> or URL; uploading several
/// files in one request would need the <c>attach://</c> scheme and is not modelled yet.
/// </summary>
public sealed partial class BotClient
{
    /// <summary>Bot API returns the edited message, so this does too; <c>null</c> markup clears the keyboard.</summary>
    public Task<BotMessage> EditMessageReplyMarkupAsync(
        BotChatId chatId,
        int messageId,
        BotReplyMarkup? replyMarkup,
        CancellationToken cancellationToken = default)
        => SendAsync(
            "editMessageReplyMarkup",
            new EditMessageReplyMarkupRequest(chatId, messageId) { ReplyMarkup = replyMarkup },
            GroupJsonContext.Default.EditMessageReplyMarkupRequest,
            GroupJsonContext.Default.ApiResponseBotMessage,
            cancellationToken);

    public Task<BotMessage[]> SendMediaGroupAsync(
        BotChatId chatId,
        IReadOnlyList<BotInputMedia> media,
        bool? disableNotification = null,
        int? messageThreadId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(media);
        if (media.Count is < 2 or > 10)
        {
            throw new ArgumentOutOfRangeException(nameof(media), media.Count, "A media group holds 2 to 10 items.");
        }

        if (media.Any(item => item is null))
        {
            throw new ArgumentException("A media group cannot contain a null item.", nameof(media));
        }

        return SendAsync(
            "sendMediaGroup",
            new SendMediaGroupRequest(chatId, [.. media])
            {
                DisableNotification = disableNotification,
                MessageThreadId = messageThreadId,
            },
            GroupJsonContext.Default.SendMediaGroupRequest,
            GroupJsonContext.Default.ApiResponseBotMessageArray,
            cancellationToken);
    }
}

/// <summary>One album item. <paramref name="Type"/> is the Bot API kind: <c>photo</c>, <c>video</c>, <c>document</c> or <c>audio</c>.</summary>
public sealed record BotInputMedia(string Type, string Media, string? Caption = null, string? ParseMode = null)
{
    public static BotInputMedia Photo(string media, string? caption = null, string? parseMode = null)
        => new("photo", media, caption, parseMode);

    public static BotInputMedia Video(string media, string? caption = null, string? parseMode = null)
        => new("video", media, caption, parseMode);

    public static BotInputMedia Document(string media, string? caption = null, string? parseMode = null)
        => new("document", media, caption, parseMode);

    public static BotInputMedia Audio(string media, string? caption = null, string? parseMode = null)
        => new("audio", media, caption, parseMode);
}

internal sealed record EditMessageReplyMarkupRequest(BotChatId ChatId, int MessageId)
{
    public BotReplyMarkup? ReplyMarkup { get; init; }
}

internal sealed record SendMediaGroupRequest(BotChatId ChatId, BotInputMedia[] Media)
{
    public bool? DisableNotification { get; init; }

    public int? MessageThreadId { get; init; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(EditMessageReplyMarkupRequest))]
[JsonSerializable(typeof(SendMediaGroupRequest))]
[JsonSerializable(typeof(BotInputMedia))]
[JsonSerializable(typeof(BotReplyMarkup))]
[JsonSerializable(typeof(BotInlineKeyboardButton))]
[JsonSerializable(typeof(ApiResponse<BotMessage>))]
[JsonSerializable(typeof(ApiResponse<BotMessage[]>))]
internal sealed partial class GroupJsonContext : JsonSerializerContext;
