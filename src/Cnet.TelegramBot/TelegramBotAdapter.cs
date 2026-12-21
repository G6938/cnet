using Cnet.BotApi;
using Telegram.Bot;
using Telegram.Bot.Args;
using Telegram.Bot.Exceptions;
using Telegram.Bot.Requests;
using Telegram.Bot.Requests.Abstractions;
using Telegram.Bot.Types;
using System.Reflection;
using Microsoft.Extensions.Logging;
using System.Text.Json;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;

namespace Cnet.TelegramBot;

/// <summary>
/// Runs the cnet engine behind <see cref="ITelegramBotClient"/>, so the existing runtime can be
/// exercised on the new transport without changing a single handler. Requests the engine does not
/// implement yet fail loudly with the Bot API method name instead of being silently dropped.
/// </summary>
public sealed class TelegramBotAdapter(
    BotClient client,
    ILogger<TelegramBotAdapter>? logger = null,
    IUnmappedUpdateSink? unmappedSink = null) : ITelegramBotClient
{
    private readonly BotClient _client = client ?? throw new ArgumentNullException(nameof(client));

    private readonly ILogger<TelegramBotAdapter>? _logger = logger;

    /// <summary>
    /// What to do with an update kind the adapter cannot map. <see cref="UnmappedUpdateKind.Throw"/>
    /// is the default so a caller notices; <see cref="UnmappedUpdateKind.Skip"/> keeps a running bot
    /// alive and logs the kind, which is what <c>UseCnetTransport()</c> selects.
    /// </summary>
    public UnmappedUpdateKind UnmappedUpdates { get; set; } = UnmappedUpdateKind.Throw;

    public bool LocalBotServer => false;

    /// <summary>
    /// Telegram's own id for this bot, learned from the first <c>getMe</c> the adapter makes. It is
    /// <c>0</c> until that call happens, because a token does not carry it.
    /// </summary>
    public long BotId { get; private set; }

    /// <summary>
    /// Ceiling for a single request, applied as a deadline on the token the engine is given. A
    /// long-poll's own <c>timeout</c> is added to it, so waiting for updates is not cut short.
    /// </summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);

    public IExceptionParser ExceptionsParser { get; set; } = new DefaultExceptionParser();

    public event AsyncEventHandler<ApiRequestEventArgs>? OnMakingApiRequest
    {
        add { }
        remove { }
    }

    public event AsyncEventHandler<ApiResponseEventArgs>? OnApiResponseReceived
    {
        add { }
        remove { }
    }

    public async Task<TResponse> SendRequest<TResponse>(
        IRequest<TResponse> request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            return await SendRequestCoreAsync<TResponse>(request, cancellationToken).ConfigureAwait(false);
        }
        catch (BotApiException exception)
        {
            throw ToTelegramException(exception);
        }
    }

    private async Task<TResponse> SendRequestCoreAsync<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken)
    {
        object? result = request switch
        {
            GetMeRequest => ToBotFullInfo(await GetMeAsync(cancellationToken).ConfigureAwait(false)),
            GetUpdatesRequest updates => await GetUpdatesAsync(updates, cancellationToken).ConfigureAwait(false),
            SendMessageRequest message => (await _client
                .SendMessageAsync(
                    RequireChatId(message.ChatId),
                    message.Text,
                    ToSendOptions(message),
                    cancellationToken)
                .ConfigureAwait(false)).ToTelegram(),
            EditMessageTextRequest edit => (await _client
                .EditMessageTextAsync(
                    RequireChatId(edit.ChatId),
                    edit.MessageId,
                    edit.Text ?? throw Unsupported(request),
                    ToEditOptions(edit),
                    cancellationToken)
                .ConfigureAwait(false)).ToTelegram(),
            SendPhotoRequest photo => (await SendPhotoAsync(photo, cancellationToken).ConfigureAwait(false)).ToTelegram(),
            SendDocumentRequest document => (await SendDocumentAsync(document, cancellationToken).ConfigureAwait(false)).ToTelegram(),
            SendStickerRequest sticker => (await SendStickerAsync(sticker, cancellationToken).ConfigureAwait(false)).ToTelegram(),
            CopyMessageRequest copy => new MessageId
            {
                Id = await _client
                .CopyMessageAsync(
                    RequireChatId(copy.ChatId),
                    RequireChatId(copy.FromChatId),
                    copy.MessageId,
                    copy.Caption,
                    new SendMessageOptions
                    {
                        ParseMode = copy.ParseMode.ToBotApiName(),
                        ReplyMarkup = copy.ReplyMarkup.ToCnet(),
                        DisableNotification = copy.DisableNotification ? true : null,
                        MessageThreadId = copy.MessageThreadId,
                    },
                    cancellationToken)
                .ConfigureAwait(false),
            },
            EditMessageReplyMarkupRequest markup => (await _client
                .EditMessageReplyMarkupAsync(
                    RequireChatId(markup.ChatId),
                    markup.MessageId,
                    markup.ReplyMarkup.ToCnet(),
                    cancellationToken)
                .ConfigureAwait(false)).ToTelegram(),
            SendMediaGroupRequest group => (await _client
                .SendMediaGroupAsync(
                    RequireChatId(group.ChatId),
                    [.. group.Media.Select(item => ToInputMedia(item))],
                    group.DisableNotification ? true : null,
                    group.MessageThreadId,
                    cancellationToken)
                .ConfigureAwait(false)).Select(message => message.ToTelegram()).ToArray(),
            ForwardMessageRequest forward => (await _client
                .ForwardMessageAsync(
                    RequireChatId(forward.ChatId),
                    RequireChatId(forward.FromChatId),
                    forward.MessageId,
                    forward.DisableNotification ? true : null,
                    cancellationToken)
                .ConfigureAwait(false)).ToTelegram(),
            ForwardMessagesRequest forwards => (await _client
                .ForwardMessagesAsync(
                    RequireChatId(forwards.ChatId),
                    RequireChatId(forwards.FromChatId),
                    [.. forwards.MessageIds],
                    forwards.DisableNotification ? true : null,
                    cancellationToken)
                .ConfigureAwait(false)).Select(id => new MessageId { Id = id.MessageId }).ToArray(),
            CopyMessagesRequest copies => (await _client
                .CopyMessagesAsync(
                    RequireChatId(copies.ChatId),
                    RequireChatId(copies.FromChatId),
                    [.. copies.MessageIds],
                    copies.DisableNotification ? true : null,
                    copies.RemoveCaption ? true : null,
                    cancellationToken)
                .ConfigureAwait(false)).Select(id => new MessageId { Id = id.MessageId }).ToArray(),
            SendVideoRequest video => (await SendMediaAsync(
                "sendVideo",
                RequireChatId(video.ChatId),
                video.Video,
                video.Caption,
                ToSendOptions(video.ParseMode, video.ReplyMarkup, video.ReplyParameters, video.DisableNotification, video.MessageThreadId),
                (chatId, reference, caption, options, ct) => _client.SendVideoAsync(chatId, reference, caption, options, ct),
                (chatId, stream, fileName, caption, options, ct) => _client.SendVideoAsync(chatId, stream, fileName, caption, options, ct),
                cancellationToken).ConfigureAwait(false)).ToTelegram(),
            SendAudioRequest audio => (await SendMediaAsync(
                "sendAudio",
                RequireChatId(audio.ChatId),
                audio.Audio,
                audio.Caption,
                ToSendOptions(audio.ParseMode, audio.ReplyMarkup, audio.ReplyParameters, audio.DisableNotification, audio.MessageThreadId),
                (chatId, reference, caption, options, ct) => _client.SendAudioAsync(chatId, reference, caption, options, ct),
                (chatId, stream, fileName, caption, options, ct) => _client.SendAudioAsync(chatId, stream, fileName, caption, options, ct),
                cancellationToken).ConfigureAwait(false)).ToTelegram(),
            SendVoiceRequest voice => (await SendMediaAsync(
                "sendVoice",
                RequireChatId(voice.ChatId),
                voice.Voice,
                voice.Caption,
                ToSendOptions(voice.ParseMode, voice.ReplyMarkup, voice.ReplyParameters, voice.DisableNotification, voice.MessageThreadId),
                (chatId, reference, caption, options, ct) => _client.SendVoiceAsync(chatId, reference, caption, options, ct),
                (chatId, stream, fileName, caption, options, ct) => _client.SendVoiceAsync(chatId, stream, fileName, caption, options, ct),
                cancellationToken).ConfigureAwait(false)).ToTelegram(),
            SendAnimationRequest animation => (await SendMediaAsync(
                "sendAnimation",
                RequireChatId(animation.ChatId),
                animation.Animation,
                animation.Caption,
                ToSendOptions(animation.ParseMode, animation.ReplyMarkup, animation.ReplyParameters, animation.DisableNotification, animation.MessageThreadId),
                (chatId, reference, caption, options, ct) => _client.SendAnimationAsync(chatId, reference, caption, options, ct),
                (chatId, stream, fileName, caption, options, ct) => _client.SendAnimationAsync(chatId, stream, fileName, caption, options, ct),
                cancellationToken).ConfigureAwait(false)).ToTelegram(),
            SendLocationRequest location => (await _client
                .SendLocationAsync(
                    RequireChatId(location.ChatId),
                    location.Latitude,
                    location.Longitude,
                    ToSendOptions(null, location.ReplyMarkup, location.ReplyParameters, location.DisableNotification, location.MessageThreadId),
                    cancellationToken)
                .ConfigureAwait(false)).ToTelegram(),
            SendContactRequest contact => (await _client
                .SendContactAsync(
                    RequireChatId(contact.ChatId),
                    contact.PhoneNumber,
                    contact.FirstName,
                    contact.LastName,
                    ToSendOptions(null, contact.ReplyMarkup, contact.ReplyParameters, contact.DisableNotification, contact.MessageThreadId),
                    cancellationToken)
                .ConfigureAwait(false)).ToTelegram(),
            EditMessageCaptionRequest caption => (await _client
                .EditMessageCaptionAsync(
                    RequireChatId(caption.ChatId),
                    caption.MessageId,
                    caption.Caption,
                    caption.ParseMode.ToBotApiName(),
                    caption.ReplyMarkup.ToCnet(),
                    cancellationToken)
                .ConfigureAwait(false)).ToTelegram(),
            PinChatMessageRequest pin => await _client
                .PinChatMessageAsync(
                    RequireChatId(pin.ChatId),
                    pin.MessageId,
                    pin.DisableNotification ? true : null,
                    cancellationToken)
                .ConfigureAwait(false),
            UnpinChatMessageRequest unpin => await _client
                .UnpinChatMessageAsync(RequireChatId(unpin.ChatId), unpin.MessageId, cancellationToken)
                .ConfigureAwait(false),
            GetChatMemberCountRequest count => await _client
                .GetChatMemberCountAsync(RequireChatId(count.ChatId), cancellationToken)
                .ConfigureAwait(false),
            BanChatMemberRequest ban => await _client
                .BanChatMemberAsync(
                    RequireChatId(ban.ChatId),
                    ban.UserId,
                    ToUnixSeconds(ban.UntilDate),
                    ban.RevokeMessages ? true : null,
                    cancellationToken)
                .ConfigureAwait(false),
            UnbanChatMemberRequest unban => await _client
                .UnbanChatMemberAsync(
                    RequireChatId(unban.ChatId),
                    unban.UserId,
                    unban.OnlyIfBanned ? true : null,
                    cancellationToken)
                .ConfigureAwait(false),
            RestrictChatMemberRequest restrict => await _client
                .RestrictChatMemberAsync(
                    RequireChatId(restrict.ChatId),
                    restrict.UserId,
                    ToCnetPermissions(restrict.Permissions),
                    restrict.UseIndependentChatPermissions ? true : null,
                    ToUnixSeconds(restrict.UntilDate),
                    cancellationToken)
                .ConfigureAwait(false),
            PromoteChatMemberRequest promote => await _client
                .PromoteChatMemberAsync(
                    RequireChatId(promote.ChatId),
                    promote.UserId,
                    new BotChatAdminRights
                    {
                        IsAnonymous = promote.IsAnonymous,
                        CanManageChat = promote.CanManageChat,
                        CanDeleteMessages = promote.CanDeleteMessages,
                        CanManageVideoChats = promote.CanManageVideoChats,
                        CanRestrictMembers = promote.CanRestrictMembers,
                        CanPromoteMembers = promote.CanPromoteMembers,
                        CanChangeInfo = promote.CanChangeInfo,
                        CanInviteUsers = promote.CanInviteUsers,
                        CanPostMessages = promote.CanPostMessages,
                        CanEditMessages = promote.CanEditMessages,
                        CanPinMessages = promote.CanPinMessages,
                        CanManageTopics = promote.CanManageTopics,
                    },
                    cancellationToken)
                .ConfigureAwait(false),
            LeaveChatRequest leave => await _client
                .LeaveChatAsync(RequireChatId(leave.ChatId), cancellationToken)
                .ConfigureAwait(false),
            SetChatTitleRequest title => await _client
                .SetChatTitleAsync(RequireChatId(title.ChatId), title.Title, cancellationToken)
                .ConfigureAwait(false),
            SetChatDescriptionRequest description => await _client
                .SetChatDescriptionAsync(RequireChatId(description.ChatId), description.Description, cancellationToken)
                .ConfigureAwait(false),
            CreateChatInviteLinkRequest invite => ToTelegramInviteLink(await _client
                .CreateChatInviteLinkAsync(
                    RequireChatId(invite.ChatId),
                    invite.Name,
                    ToUnixSeconds(invite.ExpireDate),
                    invite.MemberLimit,
                    invite.CreatesJoinRequest ? true : null,
                    cancellationToken)
                .ConfigureAwait(false)),
            DeleteMessageRequest delete => await _client
                .DeleteMessageAsync(RequireChatId(delete.ChatId), delete.MessageId, cancellationToken)
                .ConfigureAwait(false),
            AnswerCallbackQueryRequest answer => await _client
                .AnswerCallbackQueryAsync(answer.CallbackQueryId, cancellationToken: cancellationToken)
                .ConfigureAwait(false),
            SendChatActionRequest action => await _client
                .SendChatActionAsync(RequireChatId(action.ChatId), ChatActionName(action.Action), cancellationToken)
                .ConfigureAwait(false),
            GetFileRequest file => ToTelegramFile(await _client.GetFileAsync(file.FileId, cancellationToken).ConfigureAwait(false)),
            SetWebhookRequest webhook => await _client
                .SetWebhookAsync(webhook.Url, cancellationToken: cancellationToken)
                .ConfigureAwait(false),
            DeleteWebhookRequest => await _client
                .DeleteWebhookAsync(cancellationToken: cancellationToken)
                .ConfigureAwait(false),
            _ => await ForwardRawAsync<TResponse>(request, cancellationToken).ConfigureAwait(false),
        };

        return (TResponse)result!;
    }

    public async Task DownloadFile(string filePath, Stream destination, CancellationToken cancellationToken = default)
    {
        try
        {
            await _client.DownloadFileAsync(filePath, destination, cancellationToken).ConfigureAwait(false);
        }
        catch (BotApiException exception)
        {
            throw ToTelegramException(exception);
        }
    }

    public async Task DownloadFile(TGFile file, Stream destination, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(file.FilePath);
        await DownloadFile(file.FilePath!, destination, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The runtime's retry, 429 back-off and swallowed-answer paths all key on Telegram.Bot's
    /// <see cref="ApiRequestException"/>, so the engine's error is translated instead of escaping as a
    /// type nothing above the transport knows.
    /// </summary>
    private static ApiRequestException ToTelegramException(BotApiException exception)
        => new(
            exception.Description ?? "Telegram Bot API error " + exception.ErrorCode,
            exception.ErrorCode,
            new ResponseParameters
            {
                RetryAfter = exception.RetryAfter,
                MigrateToChatId = exception.MigrateToChatId,
            },
            exception);

    public async Task<bool> TestApi(CancellationToken cancellationToken = default)
    {
        try
        {
            await GetMeAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (BotApiException exception) when (exception.ErrorCode == 401)
        {
            return false;
        }
    }

    private async Task<BotUser> GetMeAsync(CancellationToken cancellationToken)
    {
        var me = await _client.GetMeAsync(cancellationToken).ConfigureAwait(false);
        BotId = me.Id;
        return me;
    }

    private async Task<Update[]> GetUpdatesAsync(GetUpdatesRequest request, CancellationToken cancellationToken)
    {
        // The poll's own timeout is Telegram's wait, not an allowance for the round trip.
        var deadline = request.Timeout is { } seconds && seconds > 0
            ? Timeout + TimeSpan.FromSeconds(seconds)
            : Timeout;

        using var limited = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limited.CancelAfter(deadline);

        var updates = await _client
            .GetUpdatesAsync(request.Offset, request.Timeout, limited.Token)
            .ConfigureAwait(false);

        var mapped = new List<Update>(updates.Length);
        foreach (var update in updates)
        {
            try
            {
                mapped.Add(update.ToTelegram());
            }
            catch (NotSupportedException exception) when (UnmappedUpdates == UnmappedUpdateKind.Skip)
            {
                // A running bot must not lose its whole poll because of one unsupported kind. The
                // update goes to the sink when one is registered, so it can be processed later; the
                // log always names it, so a missing sink is visible instead of silent.
                var kind = update.UnmappedKind() ?? "unknown";
                _logger?.UnmappedUpdate(update.UpdateId, exception.Message);

                if (unmappedSink is null)
                {
                    _logger?.UnmappedUpdateNoSink(update.UpdateId, kind);
                    continue;
                }

                // The sink is the update's only chance of being processed, so a failed write fails the
                // whole poll: the runtime then re-reads the same offset and the update is delivered
                // again, instead of being advanced past and lost.
                try
                {
                    await unmappedSink
                        .WriteAsync(update, kind, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (Exception sinkFailure) when (sinkFailure is not OperationCanceledException)
                {
                    _logger?.UnmappedUpdateSinkFailed(sinkFailure, update.UpdateId);
                    throw;
                }
            }
        }

        return [.. mapped];
    }

    private static long RequireChatId(ChatId? chatId)
        => chatId?.Identifier ?? throw new NotSupportedException(
            "The cnet adapter needs a numeric chat id; usernames are not resolved yet.");

    private static string ChatActionName(ChatAction action)
    {
        var name = action.ToString();
        var builder = new System.Text.StringBuilder(name.Length + 4);
        for (var index = 0; index < name.Length; index++)
        {
            if (char.IsUpper(name[index]) && index > 0)
            {
                builder.Append('_');
            }

            builder.Append(char.ToLowerInvariant(name[index]));
        }

        return builder.ToString();
    }

    private static BotFullInfo ToBotFullInfo(BotUser user)
        => new()
        {
            Id = user.Id,
            IsBot = user.IsBot,
            FirstName = user.FirstName,
            LastName = user.LastName,
            Username = user.Username,
        };

    private static TGFile ToTelegramFile(BotFile file)
        => new()
        {
            FileId = file.FileId,
            FileUniqueId = file.FileUniqueId,
            FileSize = file.FileSize,
            FilePath = file.FilePath,
        };


    private static SendMessageOptions ToSendOptions(SendMessageRequest message)
    {
        Reject("business_connection_id", message.BusinessConnectionId, "sendMessage");
        Reject("direct_messages_topic_id", message.DirectMessagesTopicId, "sendMessage");
        Reject("ephemeral_message_parameters", message.EphemeralMessageParameters, "sendMessage");
        Reject("entities", message.Entities, "sendMessage");
        Reject("protect_content", message.ProtectContent, "sendMessage");
        Reject("allow_paid_broadcast", message.AllowPaidBroadcast, "sendMessage");
        Reject("message_effect_id", message.MessageEffectId, "sendMessage");
        Reject("suggested_post_parameters", message.SuggestedPostParameters, "sendMessage");

        return new SendMessageOptions
        {
            ParseMode = message.ParseMode.ToBotApiName(),
            ReplyMarkup = message.ReplyMarkup.ToCnet(),
            ReplyParameters = message.ReplyParameters.ToCnet(),
            LinkPreviewOptions = message.LinkPreviewOptions.ToCnet(),
            DisableNotification = message.DisableNotification ? true : null,
            MessageThreadId = message.MessageThreadId,
        };
    }

    private static EditMessageOptions ToEditOptions(EditMessageTextRequest edit)
    {
        Reject("business_connection_id", edit.BusinessConnectionId, "editMessageText");
        Reject("entities", edit.Entities, "editMessageText");
        Reject("rich_message", edit.RichMessage, "editMessageText");

        return new EditMessageOptions
        {
            ParseMode = edit.ParseMode.ToBotApiName(),
            ReplyMarkup = edit.ReplyMarkup.ToCnet(),
            LinkPreviewOptions = edit.LinkPreviewOptions.ToCnet(),
        };
    }


    private static SendMessageOptions ToSendOptions(
        ParseMode? parseMode,
        ReplyMarkup? replyMarkup,
        ReplyParameters? replyParameters,
        bool disableNotification,
        int? messageThreadId)
        => new()
        {
            ParseMode = (parseMode ?? ParseMode.None).ToBotApiName(),
            ReplyMarkup = replyMarkup.ToCnet(),
            ReplyParameters = replyParameters.ToCnet(),
            DisableNotification = disableNotification ? true : null,
            MessageThreadId = messageThreadId,
        };

    private static BotInputMedia ToInputMedia(IAlbumInputMedia item)
    {
        ArgumentNullException.ThrowIfNull(item);

        return item switch
        {
            InputMediaPhoto photo => BotInputMedia.Photo(FileReference(photo.Media, "sendMediaGroup"), photo.Caption, photo.ParseMode.ToBotApiName()),
            InputMediaVideo video => BotInputMedia.Video(FileReference(video.Media, "sendMediaGroup"), video.Caption, video.ParseMode.ToBotApiName()),
            InputMediaAudio audio => BotInputMedia.Audio(FileReference(audio.Media, "sendMediaGroup"), audio.Caption, audio.ParseMode.ToBotApiName()),
            InputMediaDocument document => BotInputMedia.Document(FileReference(document.Media, "sendMediaGroup"), document.Caption, document.ParseMode.ToBotApiName()),
            _ => throw new NotSupportedException(
                $"The cnet engine models album items as photo, video, audio and document; '{item.Type}' is not one of them."),
        };
    }

    /// <summary>
    /// A media group carries several files, so the engine accepts references only: an upload would
    /// need the attach:// scheme, which is not modelled yet.
    /// </summary>
    private static string FileReference(InputFile? file, string method) => file switch
    {
        null => throw new NotSupportedException($"'{method}' was called without a file."),
        InputFileId id => id.Id,
        InputFileUrl url => url.Url.ToString(),
        InputFileStream => throw new NotSupportedException(
            $"The cnet engine does not upload album items yet, so '{method}' needs a file_id or an http(s) URL."),
        _ => throw new NotSupportedException($"Unsupported InputFile '{file.GetType().Name}' for '{method}'."),
    };

    private async Task<BotMessage> SendPhotoAsync(SendPhotoRequest photo, CancellationToken cancellationToken)
    {
        var chatId = RequireChatId(photo.ChatId);
        var options = ToSendOptions(photo.ParseMode, photo.ReplyMarkup, photo.ReplyParameters, photo.DisableNotification, photo.MessageThreadId);

        return photo.Photo switch
        {
            InputFileId id => await _client.SendPhotoAsync(chatId, id.Id, photo.Caption, options, cancellationToken).ConfigureAwait(false),
            InputFileUrl url => await _client.SendPhotoAsync(chatId, url.Url.ToString(), photo.Caption, options, cancellationToken).ConfigureAwait(false),
            InputFileStream file => await _client.SendPhotoAsync(chatId, file.Content, RequireFileName(file), photo.Caption, options, cancellationToken).ConfigureAwait(false),
            _ => throw UnsupportedFile(photo.Photo, "sendPhoto"),
        };
    }

    private async Task<BotMessage> SendDocumentAsync(SendDocumentRequest document, CancellationToken cancellationToken)
    {
        var chatId = RequireChatId(document.ChatId);
        var options = ToSendOptions(document.ParseMode, document.ReplyMarkup, document.ReplyParameters, document.DisableNotification, document.MessageThreadId);

        return document.Document switch
        {
            InputFileId id => await _client.SendDocumentAsync(chatId, id.Id, document.Caption, options, cancellationToken).ConfigureAwait(false),
            InputFileUrl url => await _client.SendDocumentAsync(chatId, url.Url.ToString(), document.Caption, options, cancellationToken).ConfigureAwait(false),
            InputFileStream file => await _client.SendDocumentAsync(chatId, file.Content, RequireFileName(file), document.Caption, options, cancellationToken).ConfigureAwait(false),
            _ => throw UnsupportedFile(document.Document, "sendDocument"),
        };
    }

    private async Task<BotMessage> SendStickerAsync(SendStickerRequest sticker, CancellationToken cancellationToken)
    {
        var chatId = RequireChatId(sticker.ChatId);
        var options = ToSendOptions(null, sticker.ReplyMarkup, sticker.ReplyParameters, sticker.DisableNotification, sticker.MessageThreadId);

        return sticker.Sticker switch
        {
            InputFileId id => await _client.SendStickerAsync(chatId, id.Id, options, cancellationToken).ConfigureAwait(false),
            InputFileUrl url => await _client.SendStickerAsync(chatId, url.Url.ToString(), options, cancellationToken).ConfigureAwait(false),
            InputFileStream file => await _client.SendStickerAsync(chatId, file.Content, RequireFileName(file), options, cancellationToken).ConfigureAwait(false),
            _ => throw UnsupportedFile(sticker.Sticker, "sendSticker"),
        };
    }

    private static string RequireFileName(InputFileStream file)
        => string.IsNullOrWhiteSpace(file.FileName) ? throw UnsupportedFileName() : file.FileName;

    private static NotSupportedException UnsupportedFileName()
        => new("The cnet engine needs a file name to build the upload part; InputFile.FromStream(stream, fileName) supplies one.");

    /// <summary>Telegram.Bot models these timestamps as <see cref="DateTime"/>; the wire wants unix seconds.</summary>
    private static int? ToUnixSeconds(DateTime? value)
        => value is null ? null : (int)new DateTimeOffset(value.Value.ToUniversalTime()).ToUnixTimeSeconds();

    private static DateTime? ToDateTime(int? unixSeconds)
        => unixSeconds is null ? null : DateTimeOffset.FromUnixTimeSeconds(unixSeconds.Value).UtcDateTime;

    private static BotChatPermissions ToCnetPermissions(ChatPermissions permissions)
    {
        ArgumentNullException.ThrowIfNull(permissions);

        return new BotChatPermissions
        {
            CanSendMessages = permissions.CanSendMessages,
            CanSendAudios = permissions.CanSendAudios,
            CanSendDocuments = permissions.CanSendDocuments,
            CanSendPhotos = permissions.CanSendPhotos,
            CanSendVideos = permissions.CanSendVideos,
            CanSendVideoNotes = permissions.CanSendVideoNotes,
            CanSendVoiceNotes = permissions.CanSendVoiceNotes,
            CanSendPolls = permissions.CanSendPolls,
            CanSendOtherMessages = permissions.CanSendOtherMessages,
            CanAddWebPagePreviews = permissions.CanAddWebPagePreviews,
            CanReactToMessages = permissions.CanReactToMessages,
            CanChangeInfo = permissions.CanChangeInfo,
            CanInviteUsers = permissions.CanInviteUsers,
        };
    }

    private static ChatInviteLink ToTelegramInviteLink(BotChatInviteLink link)
        => new()
        {
            InviteLink = link.InviteLink,
            Creator = link.Creator?.ToTelegram() ?? new User { Id = 0, IsBot = true, FirstName = "unknown" },
            CreatesJoinRequest = link.CreatesJoinRequest,
            IsPrimary = link.IsPrimary ?? false,
            IsRevoked = link.IsRevoked ?? false,
            Name = link.Name,
            ExpireDate = ToDateTime(link.ExpireDate),
            MemberLimit = link.MemberLimit,
        };

    private static async Task<BotMessage> SendMediaAsync(
        string method,
        long chatId,
        InputFile? file,
        string? caption,
        SendMessageOptions options,
        Func<long, string, string?, SendMessageOptions, CancellationToken, Task<BotMessage>> sendReference,
        Func<long, Stream, string, string?, SendMessageOptions, CancellationToken, Task<BotMessage>> sendStream,
        CancellationToken cancellationToken)
    {
        return file switch
        {
            null => throw new NotSupportedException($"'{method}' was called without a file."),
            InputFileId id => await sendReference(chatId, id.Id, caption, options, cancellationToken).ConfigureAwait(false),
            InputFileUrl url => await sendReference(chatId, url.Url.ToString(), caption, options, cancellationToken).ConfigureAwait(false),
            InputFileStream stream => await sendStream(chatId, stream.Content, RequireFileName(stream), caption, options, cancellationToken).ConfigureAwait(false),
            _ => throw new NotSupportedException($"Unsupported InputFile '{file.GetType().Name}' for '{method}'."),
        };
    }

    private static NotSupportedException UnsupportedFile(InputFile? file, string method)
        => new(file is null
            ? $"'{method}' was called without a file."
            : $"Unsupported InputFile '{file.GetType().Name}' for '{method}'.");

    private static void Reject(string property, object? value, string method)
    {
        if (value is null or false)
        {
            return;
        }

        throw new NotSupportedException(
            $"The cnet engine does not model '{property}' on {method} yet; the call fails instead of sending a request that loses it.");
    }

    /// <summary>
    /// Everything not mapped above goes through the engine's raw path: Telegram.Bot serialises its own
    /// request with its own options, the engine posts that exact JSON, and the result is bound back to
    /// the type Telegram.Bot's caller expects. That keeps the adapter complete without a
    /// hand-written mapping per method — but a request that carries an upload cannot be serialised,
    /// so it is refused rather than sent without the file.
    /// </summary>
    private async Task<TResponse> ForwardRawAsync<TResponse>(IRequest request, CancellationToken cancellationToken)
    {
        if (CarriesUpload(request, depth: 0))
        {
            throw Unsupported(request);
        }

        var payload = JsonSerializer.SerializeToElement(request, request.GetType(), JsonBotAPI.Options);
        if (payload.ValueKind is not JsonValueKind.Object)
        {
            throw Unsupported(request);
        }

        var result = await _client.SendRawAsync(request.MethodName, payload, cancellationToken).ConfigureAwait(false);
        if (typeof(TResponse) == typeof(JsonElement))
        {
            return (TResponse)(object)result;
        }

        return result.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
            ? default!
            : DeserializeResult<TResponse>(result.GetRawText());
    }

    /// <summary>
    /// A request that carries a local file cannot be expressed as JSON, so it must go through one of
    /// the explicit mappings above. Walking the object graph is the only reliable test: a serialised
    /// upload looks like an ordinary string.
    /// </summary>
    private static bool CarriesUpload(object? value, int depth)
    {
        if (value is null || depth > 3)
        {
            return false;
        }

        if (value is InputFile)
        {
            return true;
        }

        if (value is System.Collections.IEnumerable items and not string)
        {
            foreach (var item in items)
            {
                if (CarriesUpload(item, depth + 1))
                {
                    return true;
                }
            }

            return false;
        }

        var type = value.GetType();
        if (type.IsPrimitive || value is string || type.Namespace?.StartsWith("System", StringComparison.Ordinal) == true)
        {
            return false;
        }

        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length != 0)
            {
                continue;
            }

            if (property.PropertyType == typeof(InputFile) || CarriesUpload(property.GetValue(value), depth + 1))
            {
                return true;
            }
        }

        return false;
    }

    private static TResponse DeserializeResult<TResponse>(string json)
        => JsonSerializer.Deserialize<TResponse>(json, JsonBotAPI.Options)!;

    private static NotSupportedException Unsupported(IRequest request)
        => new($"'{request.MethodName}' carries a local file, which the raw path cannot serialise. Add an explicit mapping for it in TelegramBotAdapter with a fixture, the way the media sends are mapped.");
}

/// <summary>What the adapter does with an update kind it cannot convert.</summary>
public enum UnmappedUpdateKind
{
    /// <summary>Refuse the update; the caller sees <see cref="NotSupportedException"/>.</summary>
    Throw = 0,

    /// <summary>Log the kind and continue with the other updates in the batch.</summary>
    Skip = 1,
}

internal static partial class TelegramBotAdapterLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Skipping update {UpdateId}: {Reason}")]
    internal static partial void UnmappedUpdate(this ILogger logger, int updateId, string reason);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "The unmapped-update sink failed for update {UpdateId}; the poll is refused so the update is not lost")]
    internal static partial void UnmappedUpdateSinkFailed(this ILogger logger, Exception exception, int updateId);

    [LoggerMessage(EventId = 3, Level = LogLevel.Error, Message = "Update {UpdateId} has unmapped kind {Kind} and no IUnmappedUpdateSink is registered; it is dropped after this line")]
    internal static partial void UnmappedUpdateNoSink(this ILogger logger, int updateId, string kind);
}
