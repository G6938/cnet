using Cnet.BotApi;
using Cnet.Contracts;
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
    IUnmappedUpdateSink? unmappedSink = null) : ITelegramBotClient, IBotTransport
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
    /// How much of a message the adapter carries into Telegram.Bot's model. <c>Full</c> (the default)
    /// re-reads the whole payload, so <c>photo</c>, <c>entities</c> and replies reach a handler;
    /// <c>Fast</c> copies only the fields the runtime routes on and measured within noise of it, and is
    /// there for deployments that would rather not spend the round trip.
    /// </summary>
    public AdapterModelFidelity ModelFidelity { get; set; } = AdapterModelFidelity.Full;

    /// <summary>
    /// The engine underneath, exposed as the transport contract, so a caller that wants the raw wire
    /// does not have to reach past the adapter to find it.
    /// </summary>
    Task<JsonElement> IBotTransport.SendRawAsync(string method, JsonElement? parameters, CancellationToken cancellationToken)
        => _client.SendRawAsync(method, parameters, cancellationToken);

    Task<JsonElement> IBotTransport.SendStreamAsync(
        string method,
        string fileField,
        JsonElement? parameters,
        Stream content,
        string fileName,
        CancellationToken cancellationToken)
        => _client.SendStreamAsync(method, fileField, parameters, content, fileName, cancellationToken);

    Task IBotTransport.DownloadFileAsync(string filePath, Stream destination, CancellationToken cancellationToken)
        => _client.DownloadFileAsync(filePath, destination, cancellationToken);

    bool IBotTransport.SupportsLocalServer => _client.SupportsLocalServer;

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
            SendVideoNoteRequest note => (await SendVideoNoteAsync(note, cancellationToken).ConfigureAwait(false)).ToTelegram(),
            SendLivePhotoRequest live => (await SendLivePhotoAsync(live, cancellationToken).ConfigureAwait(false)).ToTelegram(),
            SetChatPhotoRequest chatPhoto => await SetChatPhotoAsync(chatPhoto, cancellationToken).ConfigureAwait(false),
            SetStickerSetThumbnailRequest thumbnail => await SetStickerSetThumbnailAsync(thumbnail, cancellationToken).ConfigureAwait(false),
            UploadStickerFileRequest stickerFile => ToTelegramFile(await UploadStickerFileAsync(stickerFile, cancellationToken).ConfigureAwait(false)),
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
                mapped.Add(update.ToTelegram(ModelFidelity));
            }
            catch (NotSupportedException exception) when (UnmappedUpdates == UnmappedUpdateKind.Skip)
            {
                // Refuse the batch unless the sink accepts the unsupported update.
                var kind = update.UnmappedKind() ?? "unknown";
                _logger?.UnmappedUpdate(update.UpdateId, exception.Message);

                if (unmappedSink is null)
                {
                    _logger?.UnmappedUpdateNoSink(update.UpdateId, kind);
                    throw new InvalidOperationException(
                        $"Cannot skip update {update.UpdateId} ({kind}) without an IUnmappedUpdateSink.", exception);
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

    /// <summary>
    /// Telegram's own <c>ChatId</c> already distinguishes an id from a <c>@username</c>, and the engine
    /// documents the same union, so both forms cross the adapter unchanged.
    /// </summary>
    private static BotChatId RequireChatId(ChatId? chatId) => chatId switch
    {
        null => throw new NotSupportedException("A chat id is required; this request carried none."),
        { Identifier: { } id } => new BotChatId(id),
        { Username: { } username } => new BotChatId(username),
        _ => throw new NotSupportedException("The chat id carried neither an id nor a username."),
    };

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

    private async Task<BotMessage> SendVideoNoteAsync(SendVideoNoteRequest note, CancellationToken cancellationToken)
    {
        var chatId = RequireChatId(note.ChatId);
        var options = ToSendOptions(null, note.ReplyMarkup, note.ReplyParameters, note.DisableNotification, note.MessageThreadId);

        return note.VideoNote switch
        {
            InputFileStream stream => await _client
                .SendVideoNoteAsync(chatId, stream.Content, RequireFileName(stream), note.Duration, note.Length, options, cancellationToken)
                .ConfigureAwait(false),
            InputFileId id => await _client
                .SendVideoNoteAsync(video_note: id.Id, chat_id: chatId, duration: note.Duration, length: note.Length, reply_markup: options.ReplyMarkup, reply_parameters: options.ReplyParameters, disable_notification: options.DisableNotification, message_thread_id: options.MessageThreadId, cancellationToken: cancellationToken)
                .ConfigureAwait(false),
            InputFileUrl url => await _client
                .SendVideoNoteAsync(video_note: url.Url.ToString(), chat_id: chatId, duration: note.Duration, length: note.Length, reply_markup: options.ReplyMarkup, reply_parameters: options.ReplyParameters, disable_notification: options.DisableNotification, message_thread_id: options.MessageThreadId, cancellationToken: cancellationToken)
                .ConfigureAwait(false),
            _ => throw UnsupportedFile(note.VideoNote, "sendVideoNote"),
        };
    }

    private async Task<BotMessage> SendLivePhotoAsync(SendLivePhotoRequest live, CancellationToken cancellationToken)
    {
        if (live.LivePhoto is not InputFileStream animation || live.Photo is not InputFileStream still)
        {
            throw new NotSupportedException(
                "'sendLivePhoto' needs both files as streams: the engine uploads them together, and a reference form is not modelled.");
        }

        return await _client
            .SendLivePhotoAsync(
                RequireChatId(live.ChatId),
                animation.Content,
                RequireFileName(animation),
                still.Content,
                RequireFileName(still),
                live.Caption,
                ToSendOptions(live.ParseMode, live.ReplyMarkup, live.ReplyParameters, live.DisableNotification, live.MessageThreadId),
                cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<bool> SetChatPhotoAsync(SetChatPhotoRequest request, CancellationToken cancellationToken)
    {
        var photo = request.Photo as InputFile ?? throw UnsupportedFile(request.Photo, "setChatPhoto");
        var chatId = RequireChatId(request.ChatId);

        return photo switch
        {
            InputFileStream stream => await _client.SetChatPhotoAsync(chatId, stream.Content, RequireFileName(stream), cancellationToken).ConfigureAwait(false),
            InputFileId id => await _client.SetChatPhotoAsync(chatId, id.Id, cancellationToken).ConfigureAwait(false),
            InputFileUrl url => await _client.SetChatPhotoAsync(chatId, url.Url.ToString(), cancellationToken).ConfigureAwait(false),
            _ => throw UnsupportedFile(photo, "setChatPhoto"),
        };
    }

    private async Task<bool> SetStickerSetThumbnailAsync(SetStickerSetThumbnailRequest request, CancellationToken cancellationToken)
    {
        var format = StickerFormatName(request.Format);
        if (request.Thumbnail is null)
        {
            return await _client
                .SetStickerSetThumbnailAsync(name: request.Name, user_id: request.UserId, format: format, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }

        return request.Thumbnail switch
        {
            InputFileStream stream => await _client.SetStickerSetThumbnailAsync(request.Name, request.UserId, stream.Content, RequireFileName(stream), format, cancellationToken).ConfigureAwait(false),
            InputFileId id => await _client.SetStickerSetThumbnailAsync(name: request.Name, user_id: request.UserId, format: format, thumbnail: id.Id, cancellationToken: cancellationToken).ConfigureAwait(false),
            InputFileUrl url => await _client.SetStickerSetThumbnailAsync(name: request.Name, user_id: request.UserId, format: format, thumbnail: url.Url.ToString(), cancellationToken: cancellationToken).ConfigureAwait(false),
            _ => throw UnsupportedFile(request.Thumbnail, "setStickerSetThumbnail"),
        };
    }

    private async Task<BotFile> UploadStickerFileAsync(UploadStickerFileRequest request, CancellationToken cancellationToken)
    {
        var format = StickerFormatName(request.StickerFormat);

        return request.Sticker switch
        {
            InputFileStream stream => await _client.UploadStickerFileAsync(request.UserId, stream.Content, RequireFileName(stream), format, cancellationToken).ConfigureAwait(false),
            _ => throw new NotSupportedException("'uploadStickerFile' uploads bytes; a reference would tell Telegram to fetch a file it does not have."),
        };
    }

    private static string StickerFormatName(StickerFormat format) => format switch
    {
        StickerFormat.Static => "static",
        StickerFormat.Animated => "animated",
        StickerFormat.Video => "video",
        _ => throw new NotSupportedException($"Sticker format '{format}' has no documented name."),
    };

    private static async Task<BotMessage> SendMediaAsync(
        string method,
        BotChatId chatId,
        InputFile? file,
        string? caption,
        SendMessageOptions options,
        Func<BotChatId, string, string?, SendMessageOptions, CancellationToken, Task<BotMessage>> sendReference,
        Func<BotChatId, Stream, string, string?, SendMessageOptions, CancellationToken, Task<BotMessage>> sendStream,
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
        if (MayCarryUpload(request.GetType(), depth: 0))
        {
            throw Unsupported(request);
        }

        // Source-generated metadata, not reflection: Telegram.Bot's own context describes every request
        // type it defines, so this stays valid when compiled for Native AOT.
        var payload = JsonSerializer.SerializeToElement(request, SerializerInfo(request));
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
    /// A request that can carry a local file cannot be expressed as JSON, so it must go through one of
    /// the explicit mappings above. The test walks <em>metadata</em> — the property types Telegram.Bot's
    /// own <see cref="JsonBotSerializerContext"/> describes — instead of reflecting over the object, so
    /// it stays valid in a Native AOT build where there is no member reflection to walk.
    /// </summary>
    private static bool MayCarryUpload(Type type, int depth)
    {
        if (depth > 3 || type.IsPrimitive || type.IsEnum || type == typeof(string))
        {
            return false;
        }

        if (typeof(InputFile).IsAssignableFrom(type))
        {
            return true;
        }

        var element = Nullable.GetUnderlyingType(type) ?? type;
        if (element.IsArray && element.GetElementType() is { } item)
        {
            return MayCarryUpload(item, depth + 1);
        }

        var sequence = SequenceElement(element);
        if (sequence is not null)
        {
            return MayCarryUpload(sequence, depth + 1);
        }

        if (element.Namespace?.StartsWith("System", StringComparison.Ordinal) == true)
        {
            return false;
        }

        var info = JsonBotSerializerContext.Default.GetTypeInfo(element);
        return info is not null && info.Properties.Any(property => MayCarryUpload(property.PropertyType, depth + 1));
    }

    private static Type? SequenceElement(Type type)
    {
        if (!type.IsGenericType)
        {
            return null;
        }

        var definition = type.GetGenericTypeDefinition();
        return definition == typeof(IEnumerable<>) || definition == typeof(IReadOnlyList<>)
            ? type.GetGenericArguments()[0]
            : null;
    }

    private static TResponse DeserializeResult<TResponse>(string json)
    {
        var info = JsonBotSerializerContext.Default.GetTypeInfo(typeof(TResponse))
            ?? throw new NotSupportedException(
                $"'{typeof(TResponse).Name}' has no JSON metadata in Telegram.Bot's context, so the raw path cannot bind it.");

        return (TResponse)JsonSerializer.Deserialize(json, info)!;
    }

    /// <summary>
    /// The JSON metadata Telegram.Bot ships for its own request types. Anything outside that set cannot
    /// travel the raw path at all, and says so instead of failing inside a serializer.
    /// </summary>
    private static System.Text.Json.Serialization.Metadata.JsonTypeInfo SerializerInfo(IRequest request)
        => JsonBotSerializerContext.Default.GetTypeInfo(request.GetType())
            ?? throw new NotSupportedException(
                $"'{request.GetType().Name}' has no JSON metadata in Telegram.Bot's context, so the raw path cannot serialise it.");

    private static NotSupportedException Unsupported(IRequest request)
        => new($"'{request.MethodName}' carries a local file, which the raw path cannot serialise. Add an explicit mapping for it in TelegramBotAdapter with a fixture, the way the media sends are mapped.");
}

/// <summary>What the adapter does with an update kind it cannot convert.</summary>
public enum UnmappedUpdateKind
{
    /// <summary>Refuse the update; the caller sees <see cref="NotSupportedException"/>.</summary>
    Throw = 0,

    /// <summary>Store the update in the registered sink and continue the batch.</summary>
    Skip = 1,
}

internal static partial class TelegramBotAdapterLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Update {UpdateId} cannot be mapped: {Reason}")]
    internal static partial void UnmappedUpdate(this ILogger logger, int updateId, string reason);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "The unmapped-update sink failed for update {UpdateId}; the poll is refused so the update is not lost")]
    internal static partial void UnmappedUpdateSinkFailed(this ILogger logger, Exception exception, int updateId);

    [LoggerMessage(EventId = 3, Level = LogLevel.Error, Message = "Update {UpdateId} has unmapped kind {Kind} and no IUnmappedUpdateSink is registered; polling will be retried")]
    internal static partial void UnmappedUpdateNoSink(this ILogger logger, int updateId, string kind);
}
