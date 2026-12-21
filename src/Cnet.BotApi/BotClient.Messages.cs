using System.Text.Json.Serialization;

namespace Cnet.BotApi;

/// <summary>
/// The calls the cnet runtime makes on every update. Kept in its own family so the JSON contract
/// stays small enough to audit; the generated catalogue grows from here.
/// </summary>
public sealed partial class BotClient
{
    public Task<BotMessage> EditMessageTextAsync(
        BotChatId chatId,
        int messageId,
        string text,
        CancellationToken cancellationToken = default)
        => EditMessageTextAsync(chatId, messageId, text, null, cancellationToken);

    public Task<BotMessage> EditMessageTextAsync(
        BotChatId chatId,
        int messageId,
        string text,
        EditMessageOptions? options,
        CancellationToken cancellationToken = default)
        => SendAsync(
            "editMessageText",
            new EditMessageTextRequest(chatId, messageId, text)
            {
                ParseMode = options?.ParseMode,
                ReplyMarkup = options?.ReplyMarkup,
                LinkPreviewOptions = options?.LinkPreviewOptions,
            },
            MessageEditJsonContext.Default.EditMessageTextRequest,
            BotJsonContext.Default.ApiResponseBotMessage,
            cancellationToken);

    public Task<BotMessage> EditMessageCaptionAsync(
        BotChatId chatId,
        int messageId,
        string? caption,
        string? parseMode = null,
        BotReplyMarkup? replyMarkup = null,
        CancellationToken cancellationToken = default)
        => SendAsync(
            "editMessageCaption",
            new EditMessageCaptionRequest(chatId, messageId)
            {
                Caption = caption,
                ParseMode = parseMode,
                ReplyMarkup = replyMarkup,
            },
            MessageEditJsonContext.Default.EditMessageCaptionRequest,
            BotJsonContext.Default.ApiResponseBotMessage,
            cancellationToken);

    public Task<bool> DeleteMessageAsync(BotChatId chatId, int messageId, CancellationToken cancellationToken = default)
        => SendAsync(
            "deleteMessage",
            new DeleteMessageRequest(chatId, messageId),
            MessageEditJsonContext.Default.DeleteMessageRequest,
            MessageEditJsonContext.Default.ApiResponseBoolean,
            cancellationToken);

    public Task<bool> AnswerCallbackQueryAsync(
        string callbackQueryId,
        string? text = null,
        bool showAlert = false,
        CancellationToken cancellationToken = default)
        => SendAsync(
            "answerCallbackQuery",
            new AnswerCallbackQueryRequest(callbackQueryId, text, showAlert ? true : null),
            MessageEditJsonContext.Default.AnswerCallbackQueryRequest,
            MessageEditJsonContext.Default.ApiResponseBoolean,
            cancellationToken);

    public Task<bool> SendChatActionAsync(BotChatId chatId, string action, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        return SendAsync(
            "sendChatAction",
            new SendChatActionRequest(chatId, action),
            MessageEditJsonContext.Default.SendChatActionRequest,
            MessageEditJsonContext.Default.ApiResponseBoolean,
            cancellationToken);
    }

    public Task<bool> SetMessageReactionAsync(
        BotChatId chatId,
        int messageId,
        string emoji,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(emoji);
        return SendAsync(
            "setMessageReaction",
            new SetMessageReactionRequest(chatId, messageId, [new BotReaction("emoji", emoji)]),
            MessageEditJsonContext.Default.SetMessageReactionRequest,
            MessageEditJsonContext.Default.ApiResponseBoolean,
            cancellationToken);
    }
}

public sealed record BotReaction(string Type, string Emoji);

internal sealed record EditMessageTextRequest(BotChatId ChatId, int MessageId, string Text)
{
    public string? ParseMode { get; init; }

    public BotReplyMarkup? ReplyMarkup { get; init; }

    public BotLinkPreviewOptions? LinkPreviewOptions { get; init; }
}
internal sealed record EditMessageCaptionRequest(BotChatId ChatId, int MessageId)
{
    public string? Caption { get; init; }

    public string? ParseMode { get; init; }

    public BotReplyMarkup? ReplyMarkup { get; init; }
}

internal sealed record DeleteMessageRequest(BotChatId ChatId, int MessageId);
internal sealed record AnswerCallbackQueryRequest(string CallbackQueryId, string? Text, bool? ShowAlert);
internal sealed record SendChatActionRequest(BotChatId ChatId, string Action);
internal sealed record SetMessageReactionRequest(BotChatId ChatId, int MessageId, BotReaction[] Reaction);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(EditMessageTextRequest))]
[JsonSerializable(typeof(EditMessageOptions))]
[JsonSerializable(typeof(BotReplyMarkup))]
[JsonSerializable(typeof(BotInlineKeyboardButton))]
[JsonSerializable(typeof(BotLinkPreviewOptions))]
[JsonSerializable(typeof(EditMessageCaptionRequest))]
[JsonSerializable(typeof(DeleteMessageRequest))]
[JsonSerializable(typeof(AnswerCallbackQueryRequest))]
[JsonSerializable(typeof(SendChatActionRequest))]
[JsonSerializable(typeof(SetMessageReactionRequest))]
[JsonSerializable(typeof(ApiResponse<bool>))]
internal sealed partial class MessageEditJsonContext : JsonSerializerContext;
