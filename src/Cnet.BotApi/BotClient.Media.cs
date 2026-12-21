using System.Text.Json.Serialization;

namespace Cnet.BotApi;

/// <summary>
/// The media sends the cnet runtime exposes. A file is named by <c>file_id</c> or an http(s) URL;
/// uploading bytes from disk is not modelled yet and fails loudly in the adapter instead of sending
/// a request without the file.
/// </summary>
public sealed partial class BotClient
{
    public Task<BotMessage> SendPhotoAsync(
        BotChatId chatId,
        string photo,
        string? caption = null,
        SendMessageOptions? options = null,
        CancellationToken cancellationToken = default)
        => SendAsync(
            "sendPhoto",
            new SendPhotoRequest(chatId, photo)
            {
                Caption = caption,
                ParseMode = options?.ParseMode,
                ReplyMarkup = options?.ReplyMarkup,
                ReplyParameters = options?.ReplyParameters,
                DisableNotification = options?.DisableNotification,
                MessageThreadId = options?.MessageThreadId,
            },
            MediaJsonContext.Default.SendPhotoRequest,
            BotJsonContext.Default.ApiResponseBotMessage,
            cancellationToken);

    public Task<BotMessage> SendDocumentAsync(
        BotChatId chatId,
        string document,
        string? caption = null,
        SendMessageOptions? options = null,
        CancellationToken cancellationToken = default)
        => SendAsync(
            "sendDocument",
            new SendDocumentRequest(chatId, document)
            {
                Caption = caption,
                ParseMode = options?.ParseMode,
                ReplyMarkup = options?.ReplyMarkup,
                ReplyParameters = options?.ReplyParameters,
                DisableNotification = options?.DisableNotification,
                MessageThreadId = options?.MessageThreadId,
            },
            MediaJsonContext.Default.SendDocumentRequest,
            BotJsonContext.Default.ApiResponseBotMessage,
            cancellationToken);

    public Task<BotMessage> SendStickerAsync(
        BotChatId chatId,
        string sticker,
        SendMessageOptions? options = null,
        CancellationToken cancellationToken = default)
        => SendAsync(
            "sendSticker",
            new SendStickerRequest(chatId, sticker)
            {
                ReplyMarkup = options?.ReplyMarkup,
                ReplyParameters = options?.ReplyParameters,
                DisableNotification = options?.DisableNotification,
                MessageThreadId = options?.MessageThreadId,
            },
            MediaJsonContext.Default.SendStickerRequest,
            BotJsonContext.Default.ApiResponseBotMessage,
            cancellationToken);

    public async Task<int> CopyMessageAsync(
        BotChatId chatId,
        BotChatId fromChatId,
        int messageId,
        string? caption = null,
        SendMessageOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var result = await SendAsync(
            "copyMessage",
            new CopyMessageRequest(chatId, fromChatId, messageId)
            {
                Caption = caption,
                ParseMode = options?.ParseMode,
                ReplyMarkup = options?.ReplyMarkup,
                DisableNotification = options?.DisableNotification,
                MessageThreadId = options?.MessageThreadId,
            },
            MediaJsonContext.Default.CopyMessageRequest,
            MediaJsonContext.Default.ApiResponseBotMessageId,
            cancellationToken).ConfigureAwait(false);

        return result.MessageId;
    }
}

internal sealed record SendPhotoRequest(BotChatId ChatId, string Photo)
{
    public string? Caption { get; init; }

    public string? ParseMode { get; init; }

    public BotReplyMarkup? ReplyMarkup { get; init; }

    public BotReplyParameters? ReplyParameters { get; init; }

    public bool? DisableNotification { get; init; }

    public int? MessageThreadId { get; init; }
}

internal sealed record SendDocumentRequest(BotChatId ChatId, string Document)
{
    public string? Caption { get; init; }

    public string? ParseMode { get; init; }

    public BotReplyMarkup? ReplyMarkup { get; init; }

    public BotReplyParameters? ReplyParameters { get; init; }

    public bool? DisableNotification { get; init; }

    public int? MessageThreadId { get; init; }
}

internal sealed record SendStickerRequest(BotChatId ChatId, string Sticker)
{
    public BotReplyMarkup? ReplyMarkup { get; init; }

    public BotReplyParameters? ReplyParameters { get; init; }

    public bool? DisableNotification { get; init; }

    public int? MessageThreadId { get; init; }
}

internal sealed record CopyMessageRequest(BotChatId ChatId, BotChatId FromChatId, int MessageId)
{
    public string? Caption { get; init; }

    public string? ParseMode { get; init; }

    public BotReplyMarkup? ReplyMarkup { get; init; }

    public bool? DisableNotification { get; init; }

    public int? MessageThreadId { get; init; }
}

public sealed record BotMessageId(int MessageId);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(VideoRequest))]
[JsonSerializable(typeof(AudioRequest))]
[JsonSerializable(typeof(VoiceRequest))]
[JsonSerializable(typeof(AnimationRequest))]
[JsonSerializable(typeof(SendPhotoRequest))]
[JsonSerializable(typeof(SendDocumentRequest))]
[JsonSerializable(typeof(SendStickerRequest))]
[JsonSerializable(typeof(CopyMessageRequest))]
[JsonSerializable(typeof(ApiResponse<BotMessageId>))]
internal sealed partial class MediaJsonContext : JsonSerializerContext;
