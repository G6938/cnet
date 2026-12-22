namespace Cnet.BotApi;

/// <summary>
/// The optional half of <c>sendMessage</c>. Everything here maps one-to-one onto a Bot API field,
/// so a value set on the runtime side either reaches Telegram or throws — never disappears.
/// </summary>
public sealed record SendMessageOptions
{
    /// <summary>
    /// <c>HTML</c>, <c>MarkdownV2</c> or <c>Markdown</c>. Telegram compares it case-insensitively, so any
    /// casing works; the adapter sends Telegram.Bot's spelling (<c>Html</c>) to stay byte-identical.
    /// </summary>
    public string? ParseMode { get; init; }

    public BotReplyMarkup? ReplyMarkup { get; init; }

    public BotReplyParameters? ReplyParameters { get; init; }

    public BotLinkPreviewOptions? LinkPreviewOptions { get; init; }

    public bool? DisableNotification { get; init; }

    public int? MessageThreadId { get; init; }
}

/// <summary>The optional half of <c>editMessageText</c>.</summary>
public sealed record EditMessageOptions
{
    public string? ParseMode { get; init; }

    public BotReplyMarkup? ReplyMarkup { get; init; }

    public BotLinkPreviewOptions? LinkPreviewOptions { get; init; }
}
/// <summary>Bot API <c>reply_parameters</c>, which replaced the old <c>reply_to_message_id</c>.</summary>
public sealed record BotReplyParameters(int MessageId, bool? AllowSendingWithoutReply = null);
