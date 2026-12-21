using System.Text.Json.Serialization;

namespace Cnet.BotApi;

/// <summary>
/// Moving and pinning messages, and the two positional sends. Every parameter here is one the Bot API
/// documents; anything else (business connections, effects, topics) is left to the call that owns it.
/// </summary>
public sealed partial class BotClient
{
    public Task<BotMessage> ForwardMessageAsync(
        long chatId,
        long fromChatId,
        int messageId,
        bool? disableNotification = null,
        CancellationToken cancellationToken = default)
        => SendAsync(
            "forwardMessage",
            new ForwardMessageRequest(chatId, fromChatId, messageId) { DisableNotification = disableNotification },
            ChatJsonContext.Default.ForwardMessageRequest,
            BotJsonContext.Default.ApiResponseBotMessage,
            cancellationToken);

    public Task<BotMessageId[]> ForwardMessagesAsync(
        long chatId,
        long fromChatId,
        IReadOnlyList<int> messageIds,
        bool? disableNotification = null,
        CancellationToken cancellationToken = default)
    {
        RequireMessageIds(messageIds);
        return SendAsync(
            "forwardMessages",
            new ForwardMessagesRequest(chatId, fromChatId, [.. messageIds]) { DisableNotification = disableNotification },
            ChatJsonContext.Default.ForwardMessagesRequest,
            ChatJsonContext.Default.ApiResponseBotMessageIdArray,
            cancellationToken);
    }

    public Task<BotMessageId[]> CopyMessagesAsync(
        long chatId,
        long fromChatId,
        IReadOnlyList<int> messageIds,
        bool? disableNotification = null,
        bool? removeCaption = null,
        CancellationToken cancellationToken = default)
    {
        RequireMessageIds(messageIds);
        return SendAsync(
            "copyMessages",
            new CopyMessagesRequest(chatId, fromChatId, [.. messageIds])
            {
                DisableNotification = disableNotification,
                RemoveCaption = removeCaption,
            },
            ChatJsonContext.Default.CopyMessagesRequest,
            ChatJsonContext.Default.ApiResponseBotMessageIdArray,
            cancellationToken);
    }

    public Task<bool> PinChatMessageAsync(
        long chatId,
        int messageId,
        bool? disableNotification = null,
        CancellationToken cancellationToken = default)
        => SendAsync(
            "pinChatMessage",
            new PinChatMessageRequest(chatId, messageId) { DisableNotification = disableNotification },
            ChatJsonContext.Default.PinChatMessageRequest,
            ChatJsonContext.Default.ApiResponseBoolean,
            cancellationToken);

    public Task<bool> UnpinChatMessageAsync(
        long chatId,
        int? messageId = null,
        CancellationToken cancellationToken = default)
        => SendAsync(
            "unpinChatMessage",
            new UnpinChatMessageRequest(chatId) { MessageId = messageId },
            ChatJsonContext.Default.UnpinChatMessageRequest,
            ChatJsonContext.Default.ApiResponseBoolean,
            cancellationToken);

    public Task<BotMessage> SendLocationAsync(
        long chatId,
        double latitude,
        double longitude,
        SendMessageOptions? options = null,
        CancellationToken cancellationToken = default)
        => SendAsync(
            "sendLocation",
            new SendLocationRequest(chatId, latitude, longitude)
            {
                ReplyMarkup = options?.ReplyMarkup,
                ReplyParameters = options?.ReplyParameters,
                DisableNotification = options?.DisableNotification,
                MessageThreadId = options?.MessageThreadId,
            },
            ChatJsonContext.Default.SendLocationRequest,
            BotJsonContext.Default.ApiResponseBotMessage,
            cancellationToken);

    public Task<BotMessage> SendContactAsync(
        long chatId,
        string phoneNumber,
        string firstName,
        string? lastName = null,
        SendMessageOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(phoneNumber);
        ArgumentException.ThrowIfNullOrWhiteSpace(firstName);

        return SendAsync(
            "sendContact",
            new SendContactRequest(chatId, phoneNumber, firstName)
            {
                LastName = lastName,
                ReplyMarkup = options?.ReplyMarkup,
                ReplyParameters = options?.ReplyParameters,
                DisableNotification = options?.DisableNotification,
                MessageThreadId = options?.MessageThreadId,
            },
            ChatJsonContext.Default.SendContactRequest,
            BotJsonContext.Default.ApiResponseBotMessage,
            cancellationToken);
    }

    /// <summary>Bot API allows 1 to 100 message ids per bulk call.</summary>
    private static void RequireMessageIds(IReadOnlyList<int> messageIds)
    {
        ArgumentNullException.ThrowIfNull(messageIds);
        if (messageIds.Count is < 1 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(messageIds), messageIds.Count, "A bulk call takes 1 to 100 message ids.");
        }
    }
}

internal sealed record ForwardMessageRequest(long ChatId, long FromChatId, int MessageId)
{
    public int? MessageThreadId { get; init; }

    public bool? DisableNotification { get; init; }
}

internal sealed record ForwardMessagesRequest(long ChatId, long FromChatId, int[] MessageIds)
{
    public int? MessageThreadId { get; init; }

    public bool? DisableNotification { get; init; }
}

internal sealed record CopyMessagesRequest(long ChatId, long FromChatId, int[] MessageIds)
{
    public int? MessageThreadId { get; init; }

    public bool? DisableNotification { get; init; }

    public bool? RemoveCaption { get; init; }
}

internal sealed record PinChatMessageRequest(long ChatId, int MessageId)
{
    public bool? DisableNotification { get; init; }
}

internal sealed record UnpinChatMessageRequest(long ChatId)
{
    public int? MessageId { get; init; }
}

internal sealed record SendLocationRequest(long ChatId, double Latitude, double Longitude)
{
    public double? HorizontalAccuracy { get; init; }

    public int? LivePeriod { get; init; }

    public BotReplyMarkup? ReplyMarkup { get; init; }

    public BotReplyParameters? ReplyParameters { get; init; }

    public bool? DisableNotification { get; init; }

    public int? MessageThreadId { get; init; }
}

internal sealed record SendContactRequest(long ChatId, string PhoneNumber, string FirstName)
{
    public string? LastName { get; init; }

    public string? Vcard { get; init; }

    public BotReplyMarkup? ReplyMarkup { get; init; }

    public BotReplyParameters? ReplyParameters { get; init; }

    public bool? DisableNotification { get; init; }

    public int? MessageThreadId { get; init; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ForwardMessageRequest))]
[JsonSerializable(typeof(ForwardMessagesRequest))]
[JsonSerializable(typeof(CopyMessagesRequest))]
[JsonSerializable(typeof(PinChatMessageRequest))]
[JsonSerializable(typeof(UnpinChatMessageRequest))]
[JsonSerializable(typeof(SendLocationRequest))]
[JsonSerializable(typeof(SendContactRequest))]
[JsonSerializable(typeof(BotReplyMarkup))]
[JsonSerializable(typeof(BotInlineKeyboardButton))]
[JsonSerializable(typeof(BotReplyParameters))]
[JsonSerializable(typeof(ApiResponse<bool>))]
[JsonSerializable(typeof(ApiResponse<BotMessage>))]
[JsonSerializable(typeof(ApiResponse<BotMessage[]>))]
[JsonSerializable(typeof(ApiResponse<BotMessageId[]>))]
internal sealed partial class ChatJsonContext : JsonSerializerContext;
