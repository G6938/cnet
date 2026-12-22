#nullable enable

using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cnet.Contracts;

// The shapes the update stream is written in. Everything else the Bot API can return is generated
// into Generated/BotApiModels.Generated.cs from the checked-in schema.

/// <summary>A chat a message can arrive in.</summary>
public sealed record BotChat(long Id, string Type)
{
    public string? Title { get; init; }

    public string? Username { get; init; }

    public string? FirstName { get; init; }

    /// <summary>A forum supergroup routes messages by <c>message_thread_id</c>.</summary>
    public bool? IsForum { get; init; }

    public bool? IsDirectMessages { get; init; }

    public bool? HasPrivateForwards { get; init; }

    public bool? HasRestrictedVoiceAndVideoMessages { get; init; }

    public bool? JoinToSendMessages { get; init; }

    public bool? JoinByRequest { get; init; }

    public bool? CanSendPaidMedia { get; init; }

    public bool? HasAggressiveAntiSpamEnabled { get; init; }

    public bool? HasHiddenMembers { get; init; }

    public bool? HasProtectedContent { get; init; }

    public bool? HasVisibleHistory { get; init; }

    public bool? CanSetStickerSet { get; init; }
}

/// <summary>A Telegram user. Fields cnet's runtime does not need are preserved in
/// <see cref="BotMessage.AdditionalData"/> rather than modelled here.</summary>
public sealed record BotUser(long Id, bool IsBot, string FirstName, string? Username = null)
{
    public string? LastName { get; init; }

    public string? LanguageCode { get; init; }

    /// <summary>Null when Telegram did not send the flag, which is not the same as <c>false</c>.</summary>
    public bool? IsPremium { get; init; }

    public bool? AddedToAttachmentMenu { get; init; }
}

public sealed class BotMessage
{
    public int MessageId { get; set; }

    /// <summary>Unix seconds, exactly as the Bot API sends it.</summary>
    public long Date { get; set; }

    public BotChat Chat { get; set; } = null!;

    public string? Text { get; set; }

    public string? Caption { get; set; }

    public BotUser? From { get; set; }

    /// <summary>Set for every part of an album.</summary>
    public string? MediaGroupId { get; set; }

    /// <summary>Set when the message belongs to a forum topic; it is the thread a reply must carry.</summary>
    public bool? IsTopicMessage { get; set; }

    public bool? IsAutomaticForward { get; set; }

    public bool? HasProtectedContent { get; set; }

    public bool? IsFromOffline { get; set; }

    public bool? IsPaidPost { get; set; }

    public bool? ShowCaptionAboveMedia { get; set; }

    public bool? HasMediaSpoiler { get; set; }

    /// <summary>Service messages Telegram sends instead of text; they carry no content.</summary>
    public bool? DeleteChatPhoto { get; set; }

    public bool? GroupChatCreated { get; set; }

    public bool? SupergroupChatCreated { get; set; }

    public bool? ChannelChatCreated { get; set; }

    /// <summary>Fields the contract does not model, kept so nothing is lost on a round trip.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalData { get; set; }
}

public sealed class BotUpdate
{
    public int UpdateId { get; set; }

    public BotMessage? Message { get; set; }

    public BotMessage? EditedMessage { get; set; }

    public BotCallbackQuery? CallbackQuery { get; set; }

    /// <summary>Update types cnet does not route yet (reactions, payments, …), kept verbatim.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalData { get; set; }
}

public sealed record BotCallbackQuery(string Id, BotUser From, string ChatInstance, string? Data = null, BotMessage? Message = null);

/// <summary>A chat, with every field the runtime does not model kept in extension data.</summary>
public sealed record BotChatMember(string Status, BotUser User)
{
    public bool? IsAnonymous { get; init; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalData { get; set; }
}

public sealed record BotChatInviteLink(string InviteLink, bool CreatesJoinRequest)
{
    public BotUser? Creator { get; init; }

    public bool? IsPrimary { get; init; }

    public bool? IsRevoked { get; init; }

    public string? Name { get; init; }

    public int? ExpireDate { get; init; }

    public int? MemberLimit { get; init; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalData { get; set; }
}

public sealed record BotFile(string FileId, string FileUniqueId, long? FileSize, string? FilePath);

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

/// <summary>Bot API <c>link_preview_options</c>, which replaced <c>disable_web_page_preview</c>.</summary>
public sealed record BotLinkPreviewOptions(bool? IsDisabled = null, string? Url = null, bool? PreferSmallMedia = null)
{
    public static BotLinkPreviewOptions Disabled { get; } = new() { IsDisabled = true };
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
