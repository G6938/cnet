using System.Text.Json;
using System.Collections.Frozen;
using Cnet.BotApi;
using Cnet.Contracts;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.Payments;
using Telegram.Bot;
using Telegram.Bot.Types.ReplyMarkups;

namespace Cnet.TelegramBot;

/// <summary>
/// Converts between the two model sets. Only fields the cnet contracts model are carried: on this
/// path Telegram.Bot has already parsed the JSON, so anything it dropped is not recoverable. Wire
/// payloads keep their unknowns through <c>BotUpdate.AdditionalData</c> when they are parsed by the
/// engine directly.
/// </summary>
public static class TelegramModelMapper
{
    public static BotUser ToCnet(this User user)
    {
        ArgumentNullException.ThrowIfNull(user);

        return new BotUser(user.Id, user.IsBot, user.FirstName, user.Username)
        {
            LastName = user.LastName,
            LanguageCode = user.LanguageCode,
        };
    }

    public static BotChat ToCnet(this Chat chat)
    {
        ArgumentNullException.ThrowIfNull(chat);

        return new BotChat(chat.Id, chat.Type.ToString().ToLowerInvariant())
        {
            Title = chat.Title,
            Username = chat.Username,
            FirstName = chat.FirstName,
        };
    }

    public static BotMessage ToCnet(this Message message)
    {
        ArgumentNullException.ThrowIfNull(message);

        return new BotMessage
        {
            MessageId = message.Id,
            Date = new DateTimeOffset(DateTime.SpecifyKind(message.Date, DateTimeKind.Utc)).ToUnixTimeSeconds(),
            Chat = message.Chat.ToCnet(),
            Text = message.Text,
            Caption = message.Caption,
            From = message.From?.ToCnet(),
            MediaGroupId = message.MediaGroupId,
        };
    }

    public static BotCallbackQuery ToCnet(this CallbackQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);

        return new BotCallbackQuery(
            query.Id,
            query.From.ToCnet(),
            query.ChatInstance,
            query.Data,
            query.Message is null ? null : query.Message.ToCnet());
    }

    public static BotUpdate ToCnet(this Update update)
    {
        ArgumentNullException.ThrowIfNull(update);

        return new BotUpdate
        {
            UpdateId = update.Id,
            Message = update.Message?.ToCnet(),
            EditedMessage = update.EditedMessage?.ToCnet(),
            CallbackQuery = update.CallbackQuery?.ToCnet(),
        };
    }

    /// <summary>A chat as Telegram.Bot's model, extension data included.</summary>
    public static Chat ToTelegramFull(this BotChat chat)
    {
        ArgumentNullException.ThrowIfNull(chat);

        return DeserializeTelegram<Chat>(
            JsonSerializer.SerializeToElement(chat, BotModelJsonContext.Default.BotChat),
            "chat");
    }

    /// <summary>A user as Telegram.Bot's model, every field Telegram sent.</summary>
    public static User ToTelegramFull(this BotUser user)
    {
        ArgumentNullException.ThrowIfNull(user);

        return DeserializeTelegram<User>(
            JsonSerializer.SerializeToElement(user, BotModelJsonContext.Default.BotUser),
            "user");
    }

    /// <summary>
    /// A message as Telegram.Bot's model, carrying every field the payload had — including the ones in
    /// the message's extension data, such as <c>photo</c>, <c>entities</c> and <c>reply_to_message</c>.
    /// It costs a JSON round trip per message, which is why <see cref="AdapterModelFidelity.Fast"/>
    /// stays the default.
    /// </summary>
    public static Message ToTelegramFull(this BotMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        return DeserializeTelegram<Message>(
            JsonSerializer.SerializeToElement(message, BotModelJsonContext.Default.BotMessage),
            "message");
    }

    /// <summary>
    /// Telegram sends the same handful of chat type strings in every update, so they are parsed once.
    /// </summary>
    private static readonly FrozenDictionary<string, ChatType> ChatTypes =
        Enum.GetValues<ChatType>().ToFrozenDictionary(type => type.ToString().ToLowerInvariant(), StringComparer.Ordinal);

    /// <summary>A chat as Telegram.Bot's model, from the fields the runtime routes on.</summary>
    public static Chat ToTelegram(this BotChat chat)
    {
        ArgumentNullException.ThrowIfNull(chat);

        return new Chat
        {
            Id = chat.Id,
            Type = ChatTypes.TryGetValue(chat.Type, out var type)
                ? type
                : throw new NotSupportedException($"Unknown chat type '{chat.Type}'."),
            Title = chat.Title,
            Username = chat.Username,
            FirstName = chat.FirstName,
        };
    }

    /// <summary>A user as Telegram.Bot's model, from the fields the runtime routes on.</summary>
    public static User ToTelegram(this BotUser user)
    {
        ArgumentNullException.ThrowIfNull(user);

        return new User
        {
            Id = user.Id,
            IsBot = user.IsBot,
            FirstName = user.FirstName,
            LastName = user.LastName,
            Username = user.Username,
            LanguageCode = user.LanguageCode,
        };
    }

    /// <summary>A message as Telegram.Bot's model, from the fields the runtime routes on.</summary>
    public static Message ToTelegram(this BotMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        return new Message
        {
            Id = message.MessageId,
            Date = DateTimeOffset.FromUnixTimeSeconds(message.Date).UtcDateTime,
            Chat = message.Chat.ToTelegram(),
            Text = message.Text,
            Caption = message.Caption,
            From = message.From?.ToTelegram(),
            MediaGroupId = message.MediaGroupId,
        };
    }

    /// <summary>A callback query as Telegram.Bot's model.</summary>
    public static CallbackQuery ToTelegram(this BotCallbackQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);

        return new CallbackQuery
        {
            Id = query.Id,
            From = query.From.ToTelegram(),
            ChatInstance = query.ChatInstance,
            Data = query.Data,
            Message = query.Message?.ToTelegram(),
        };
    }

    private static CallbackQuery ToTelegramFull(this BotCallbackQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);

        return DeserializeTelegram<CallbackQuery>(
            JsonSerializer.SerializeToElement(query, BotModelJsonContext.Default.BotCallbackQuery),
            "callback_query");
    }

    /// <summary>
    /// Converts an engine update into Telegram.Bot's model. Update kinds the engine models directly
    /// are mapped; kinds it keeps only in extension data are mapped here from the raw JSON, and any
    /// kind left over throws instead of vanishing — a silently empty update is worse than a loud one.
    /// </summary>
    /// <summary>
    /// The documented kind this update carries that the mapper does not build, or <c>null</c> when it
    /// builds every part. A skipped kind can then be recorded with the name Telegram used.
    /// </summary>
    /// <summary>
    /// Every documented update kind, each with the Telegram.Bot property it fills. One table drives
    /// both the conversion and the "can this adapter build it" answer, so the two cannot drift.
    /// </summary>
    public static IReadOnlyCollection<string> MappedKinds => Mapped.Keys;

    private static readonly Dictionary<string, Action<Update, JsonElement, string>> Mapped = new(StringComparer.Ordinal)
    {
        ["message"] = (u, _, _) => { },
        ["edited_message"] = (u, _, _) => { },
        ["callback_query"] = (u, _, _) => { },
        ["channel_post"] = (u, v, k) => u.ChannelPost = DeserializeTelegram<Message>(v, k),
        ["edited_channel_post"] = (u, v, k) => u.EditedChannelPost = DeserializeTelegram<Message>(v, k),
        ["business_connection"] = (u, v, k) => u.BusinessConnection = DeserializeTelegram<BusinessConnection>(v, k),
        ["business_message"] = (u, v, k) => u.BusinessMessage = DeserializeTelegram<Message>(v, k),
        ["edited_business_message"] = (u, v, k) => u.EditedBusinessMessage = DeserializeTelegram<Message>(v, k),
        ["deleted_business_messages"] = (u, v, k) => u.DeletedBusinessMessages = DeserializeTelegram<BusinessMessagesDeleted>(v, k),
        ["guest_message"] = (u, v, k) => u.GuestMessage = DeserializeTelegram<Message>(v, k),
        ["message_reaction"] = (u, v, k) => u.MessageReaction = DeserializeTelegram<MessageReactionUpdated>(v, k),
        ["message_reaction_count"] = (u, v, k) => u.MessageReactionCount = DeserializeTelegram<MessageReactionCountUpdated>(v, k),
        ["inline_query"] = (u, v, k) => u.InlineQuery = DeserializeTelegram<InlineQuery>(v, k),
        ["chosen_inline_result"] = (u, v, k) => u.ChosenInlineResult = DeserializeTelegram<ChosenInlineResult>(v, k),
        ["widget_query"] = (u, v, k) => u.WidgetQuery = DeserializeTelegram<WidgetQuery>(v, k),
        ["shared_widget_query"] = (u, v, k) => u.SharedWidgetQuery = DeserializeTelegram<SharedWidgetQuery>(v, k),
        ["shipping_query"] = (u, v, k) => u.ShippingQuery = DeserializeTelegram<ShippingQuery>(v, k),
        ["pre_checkout_query"] = (u, v, k) => u.PreCheckoutQuery = DeserializeTelegram<PreCheckoutQuery>(v, k),
        ["purchased_paid_media"] = (u, v, k) => u.PurchasedPaidMedia = DeserializeTelegram<PaidMediaPurchased>(v, k),
        ["poll"] = (u, v, k) => u.Poll = DeserializeTelegram<Poll>(v, k),
        ["poll_answer"] = (u, v, k) => u.PollAnswer = DeserializeTelegram<PollAnswer>(v, k),
        ["my_chat_member"] = (u, v, k) => u.MyChatMember = DeserializeTelegram<ChatMemberUpdated>(v, k),
        ["chat_member"] = (u, v, k) => u.ChatMember = DeserializeTelegram<ChatMemberUpdated>(v, k),
        ["chat_join_request"] = (u, v, k) => u.ChatJoinRequest = DeserializeTelegram<ChatJoinRequest>(v, k),
        ["chat_boost"] = (u, v, k) => u.ChatBoost = DeserializeTelegram<ChatBoostUpdated>(v, k),
        ["removed_chat_boost"] = (u, v, k) => u.RemovedChatBoost = DeserializeTelegram<ChatBoostRemoved>(v, k),
        ["managed_bot"] = (u, v, k) => u.ManagedBot = DeserializeTelegram<ManagedBotUpdated>(v, k),
        ["subscription"] = (u, v, k) => u.Subscription = DeserializeTelegram<Telegram.Bot.Types.BotSubscriptionUpdated>(v, k),
        ["stopped_message_generation"] = (u, v, k) => u.StoppedMessageGeneration = DeserializeTelegram<MessageGenerationStopped>(v, k),
    };

    public static string? UnmappedKind(this BotUpdate update)
    {
        ArgumentNullException.ThrowIfNull(update);

        if (update.AdditionalData is not { Count: > 0 } extra)
        {
            return null;
        }

        foreach (var kind in extra.Keys)
        {
            if (!Mapped.ContainsKey(kind))
            {
                return kind;
            }
        }

        return null;
    }

    /// <summary>
    /// Converts an engine update into Telegram.Bot's model. <paramref name="fidelity"/> decides how
    /// much of a modelled message survives: <see cref="AdapterModelFidelity.Fast"/> copies the fields
    /// the runtime routes on, <see cref="AdapterModelFidelity.Full"/> re-reads the whole payload so a
    /// handler sees every field Telegram sent.
    /// </summary>
    public static Update ToTelegram(this BotUpdate update, AdapterModelFidelity fidelity = AdapterModelFidelity.Fast)
    {
        ArgumentNullException.ThrowIfNull(update);

        var full = fidelity == AdapterModelFidelity.Full;
        var result = new Update
        {
            Id = update.UpdateId,
            Message = full ? update.Message?.ToTelegramFull() : update.Message?.ToTelegram(),
            EditedMessage = full ? update.EditedMessage?.ToTelegramFull() : update.EditedMessage?.ToTelegram(),
            CallbackQuery = full ? update.CallbackQuery?.ToTelegramFull() : update.CallbackQuery?.ToTelegram(),
        };

        if (update.AdditionalData is not { Count: > 0 } extra)
        {
            return result;
        }

        // A kind the mapper cannot build is refused before anything else, by name, so a caller that
        // skips it can record exactly what it skipped instead of parsing an exception message.
        if (update.UnmappedKind() is { } unmapped)
        {
            throw Unmapped(unmapped);
        }

        foreach (var (kind, value) in extra)
        {
            Mapped[kind](result, value, kind);
        }

        return result;
    }

    private static T DeserializeTelegram<T>(ReadOnlySpan<byte> utf8, string kind)
    {
        try
        {
            var info = JsonBotSerializerContext.Default.GetTypeInfo(typeof(T))
                ?? throw new NotSupportedException(
                    $"Telegram.Bot's context has no metadata for '{typeof(T).Name}', so the '{kind}' update cannot be bound.");

            return (T)(System.Text.Json.JsonSerializer.Deserialize(utf8, info)
                ?? throw new NotSupportedException($"The '{kind}' update deserialized to null."));
        }
        catch (System.Text.Json.JsonException exception)
        {
            throw new NotSupportedException(
                $"The '{kind}' update cannot be converted to Telegram.Bot's model; add a mapping in TelegramModelMapper.ToTelegram.", exception);
        }
    }

    private static T DeserializeTelegram<T>(System.Text.Json.JsonElement value, string kind)
    {
        try
        {
            // Telegram.Bot's own context carries the metadata for every type it defines, so this binds
            // without reflection and stays valid in a Native AOT build.
            var info = JsonBotSerializerContext.Default.GetTypeInfo(typeof(T))
                ?? throw new NotSupportedException(
                    $"Telegram.Bot's context has no metadata for '{typeof(T).Name}', so the '{kind}' update cannot be bound.");

            return (T)(System.Text.Json.JsonSerializer.Deserialize(value.GetRawText(), info)
                ?? throw new NotSupportedException($"The '{kind}' update deserialized to null."));
        }
        catch (System.Text.Json.JsonException exception)
        {
            throw new NotSupportedException(
                $"The '{kind}' update cannot be converted to Telegram.Bot's model; add a mapping in TelegramModelMapper.ToTelegram.", exception);
        }
    }

    private static NotSupportedException Unmapped(string kind)
        => new($"The cnet adapter does not map the '{kind}' update kind yet. Add it to TelegramModelMapper.ToTelegram; until then the update is refused rather than delivered empty.");

    public static BotReplyMarkup? ToCnet(this ReplyMarkup? markup) => markup switch
    {
        null => null,
        InlineKeyboardMarkup inline => BotReplyMarkup.Inline(
            [.. inline.InlineKeyboard.Select(row => row.Select(button => button.ToCnet()).ToArray())]),
        ReplyKeyboardMarkup keyboard => BotReplyMarkup.Reply(
            [.. keyboard.Keyboard.Select(row => row.Select(key => key.Text).ToArray())],
            keyboard.ResizeKeyboard,
            keyboard.OneTimeKeyboard,
            keyboard.InputFieldPlaceholder),
        ReplyKeyboardRemove remove => BotReplyMarkup.Remove() with { Selective = remove.Selective ? true : null },
        ForceReplyMarkup force => BotReplyMarkup.Force(force.InputFieldPlaceholder) with
        {
            Selective = force.Selective ? true : null,
        },
        _ => throw new NotSupportedException($"The cnet engine does not model reply markup '{markup.GetType().Name}'."),
    };

    public static BotInlineKeyboardButton ToCnet(this InlineKeyboardButton button)
    {
        ArgumentNullException.ThrowIfNull(button);

        if (button.WebApp is not null || button.LoginUrl is not null || button.SwitchInlineQuery is not null
            || button.CallbackGame is not null || button.Pay is true || button.CopyText is not null)
        {
            throw new NotSupportedException(
                $"The cnet engine models inline buttons as text + callback_data or url only; '{button.Text}' needs a field the engine does not have yet.");
        }

        return new BotInlineKeyboardButton(button.Text, button.CallbackData, button.Url);
    }

    public static BotReplyParameters? ToCnet(this ReplyParameters? parameters)
        => parameters is null
            ? null
            : new BotReplyParameters(
                parameters.MessageId ?? throw UnsupportedReplyParameters(),
                parameters.AllowSendingWithoutReply);

    public static BotLinkPreviewOptions? ToCnet(this LinkPreviewOptions? options)
        => options is null
            ? null
            : new BotLinkPreviewOptions(options.IsDisabled, options.Url, options.PreferSmallMedia);

    /// <summary>
    /// The value Telegram.Bot puts on the wire. Telegram compares <c>parse_mode</c> case-insensitively,
    /// and matching the established client byte for byte is what makes the wire-parity tests meaningful.
    /// </summary>
    public static string? ToBotApiName(this ParseMode parseMode) => parseMode switch
    {
        ParseMode.None => null,
        ParseMode.Html => "Html",
        ParseMode.MarkdownV2 => "MarkdownV2",
        ParseMode.Markdown => "Markdown",
        _ => throw new NotSupportedException($"Unknown parse mode '{parseMode}'."),
    };

    private static NotSupportedException UnsupportedReplyParameters()
        => new("The cnet engine replies to a concrete message id; reply_parameters without message_id is not modelled.");
}
