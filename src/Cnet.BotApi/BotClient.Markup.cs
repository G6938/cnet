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

/// <summary>
/// Bot API <c>reply_markup</c> as one flat record. The wire format is a union of four object shapes
/// that Telegram tells apart by which fields are present, so modelling the union as separate types
/// would only add a discriminator that Telegram does not accept. Unset fields are omitted.
/// </summary>
public sealed record BotReplyMarkup
{
    public BotInlineKeyboardButton[][]? InlineKeyboard { get; init; }

    public string[][]? Keyboard { get; init; }

    public bool? ResizeKeyboard { get; init; }

    public bool? OneTimeKeyboard { get; init; }

    public bool? IsPersistent { get; init; }

    public string? InputFieldPlaceholder { get; init; }

    public bool? RemoveKeyboard { get; init; }

    public bool? ForceReply { get; init; }

    public bool? Selective { get; init; }

    public static BotReplyMarkup Inline(params BotInlineKeyboardButton[][] rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return new BotReplyMarkup { InlineKeyboard = rows };
    }

    public static BotReplyMarkup Reply(
        string[][] rows,
        bool resizeKeyboard = false,
        bool oneTimeKeyboard = false,
        string? inputFieldPlaceholder = null)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return new BotReplyMarkup
        {
            Keyboard = rows,
            ResizeKeyboard = resizeKeyboard ? true : null,
            OneTimeKeyboard = oneTimeKeyboard ? true : null,
            InputFieldPlaceholder = inputFieldPlaceholder,
        };
    }

    public static BotReplyMarkup Remove() => new() { RemoveKeyboard = true };

    public static BotReplyMarkup Force(string? inputFieldPlaceholder = null)
        => new() { ForceReply = true, InputFieldPlaceholder = inputFieldPlaceholder };
}

/// <summary>One inline keyboard button. <c>callback_data</c>, <c>url</c> or a Mini App entry fills it.</summary>
public sealed record BotInlineKeyboardButton(string Text, string? CallbackData = null, string? Url = null);

/// <summary>Bot API <c>reply_parameters</c>, which replaced the old <c>reply_to_message_id</c>.</summary>
public sealed record BotReplyParameters(int MessageId, bool? AllowSendingWithoutReply = null);

/// <summary>Bot API <c>link_preview_options</c>, which replaced <c>disable_web_page_preview</c>.</summary>
public sealed record BotLinkPreviewOptions(bool? IsDisabled = null, string? Url = null, bool? PreferSmallMedia = null)
{
    public static BotLinkPreviewOptions Disabled { get; } = new() { IsDisabled = true };
}
