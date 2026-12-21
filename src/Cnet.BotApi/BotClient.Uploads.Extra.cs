using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Cnet.BotApi;

/// <summary>
/// Uploads for the file-taking methods beyond the media sends: a video note, a live photo, a chat
/// photo, a sticker set thumbnail, a sticker file and a webhook certificate. Each one sends the bytes
/// as a named multipart part and every other parameter as a string part, so no call is refused for
/// carrying a file.
/// </summary>
public sealed partial class BotClient
{
    public Task<BotMessage> SendVideoNoteAsync(
        BotChatId chatId,
        Stream videoNote,
        string fileName,
        int? duration = null,
        int? length = null,
        SendMessageOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        RequireUpload(videoNote, nameof(videoNote));
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        return SendMultipartAsync(
            "sendVideoNote",
            new SendVideoNoteRequest
            {
                ChatId = chatId,
                VideoNote = fileName,
                Duration = duration,
                Length = length,
                ReplyMarkup = options?.ReplyMarkup,
                ReplyParameters = options?.ReplyParameters,
                DisableNotification = options?.DisableNotification,
                MessageThreadId = options?.MessageThreadId,
            },
            Generated<SendVideoNoteRequest>(),
            videoNote,
            "video_note",
            fileName,
            Generated<ApiResponse<BotMessage>>(),
            cancellationToken);
    }

    public Task<BotMessage> SendLivePhotoAsync(
        BotChatId chatId,
        Stream livePhoto,
        string livePhotoName,
        Stream photo,
        string photoName,
        string? caption = null,
        SendMessageOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        RequireUpload(livePhoto, nameof(livePhoto));
        RequireUpload(photo, nameof(photo));
        ArgumentException.ThrowIfNullOrWhiteSpace(livePhotoName);
        ArgumentException.ThrowIfNullOrWhiteSpace(photoName);

        // Telegram wants both files in one request: the animation and the still it plays from.
        return SendMultipartManyAsync(
            "sendLivePhoto",
            new SendLivePhotoRequest
            {
                ChatId = chatId,
                LivePhoto = livePhotoName,
                Photo = photoName,
                Caption = caption,
                ParseMode = options?.ParseMode,
                ReplyMarkup = options?.ReplyMarkup,
                ReplyParameters = options?.ReplyParameters,
                DisableNotification = options?.DisableNotification,
                MessageThreadId = options?.MessageThreadId,
            },
            Generated<SendLivePhotoRequest>(),
            [("live_photo", livePhoto, livePhotoName), ("photo", photo, photoName)],
            Generated<ApiResponse<BotMessage>>(),
            cancellationToken);
    }

    public Task<bool> SetChatPhotoAsync(
        BotChatId chatId,
        Stream photo,
        string fileName,
        CancellationToken cancellationToken = default)
    {
        RequireUpload(photo, nameof(photo));
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        return SendMultipartAsync(
            "setChatPhoto",
            new SetChatPhotoRequest { ChatId = chatId, Photo = fileName },
            Generated<SetChatPhotoRequest>(),
            photo,
            "photo",
            fileName,
            Generated<ApiResponse<bool>>(),
            cancellationToken);
    }

    public Task<bool> SetStickerSetThumbnailAsync(
        string name,
        long userId,
        Stream thumbnail,
        string fileName,
        string format,
        CancellationToken cancellationToken = default)
    {
        RequireUpload(thumbnail, nameof(thumbnail));
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentException.ThrowIfNullOrWhiteSpace(format);

        return SendMultipartAsync(
            "setStickerSetThumbnail",
            new SetStickerSetThumbnailRequest
            {
                Name = name,
                UserId = userId,
                Format = format,
                Thumbnail = fileName,
            },
            Generated<SetStickerSetThumbnailRequest>(),
            thumbnail,
            "thumbnail",
            fileName,
            Generated<ApiResponse<bool>>(),
            cancellationToken);
    }

    public Task<BotFile> UploadStickerFileAsync(
        long userId,
        Stream sticker,
        string fileName,
        string stickerFormat,
        CancellationToken cancellationToken = default)
    {
        RequireUpload(sticker, nameof(sticker));
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentException.ThrowIfNullOrWhiteSpace(stickerFormat);

        return SendMultipartAsync(
            "uploadStickerFile",
            new UploadStickerFileRequest
            {
                UserId = userId,
                Sticker = fileName,
                StickerFormat = stickerFormat,
            },
            Generated<UploadStickerFileRequest>(),
            sticker,
            "sticker",
            fileName,
            Generated<ApiResponse<BotFile>>(),
            cancellationToken);
    }

    public Task<bool> SetWebhookAsync(
        string url,
        Stream certificate,
        string fileName,
        string? ipAddress = null,
        int? maxConnections = null,
        string[]? allowedUpdates = null,
        bool? dropPendingUpdates = null,
        string? secretToken = null,
        CancellationToken cancellationToken = default)
    {
        RequireUpload(certificate, nameof(certificate));
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        return SendMultipartAsync(
            "setWebhook",
            new SetWebhookRequest(url, secretToken, dropPendingUpdates, allowedUpdates, maxConnections)
            {
                Certificate = fileName,
                IpAddress = ipAddress,
            },
            WebhookJsonContext.Default.SetWebhookRequest,
            certificate,
            "certificate",
            fileName,
            Generated<ApiResponse<bool>>(),
            cancellationToken);
    }

    /// <summary>
    /// An album whose items are bytes: each upload becomes an <c>attach://</c> reference inside the
    /// media array and a matching part in the same request, which is the only shape Telegram accepts
    /// for several files at once.
    /// </summary>
    public Task<BotMessage[]> SendMediaGroupAsync(
        BotChatId chatId,
        IReadOnlyList<BotMediaUpload> media,
        bool? disableNotification = null,
        int? messageThreadId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(media);
        if (media.Count is < 2 or > 10)
        {
            throw new ArgumentException("An album carries between 2 and 10 items.", nameof(media));
        }

        var parts = new List<(string Field, Stream Content, string FileName)>(media.Count);
        var items = new BotInputMedia[media.Count];

        for (var index = 0; index < media.Count; index++)
        {
            var item = media[index];
            RequireUpload(item.Content, nameof(media));
            ArgumentException.ThrowIfNullOrWhiteSpace(item.FileName);

            var field = $"file{index}";
            parts.Add((field, item.Content, item.FileName));
            items[index] = item.Media with { Media = "attach://" + field };
        }

        return SendMultipartManyAsync(
            "sendMediaGroup",
            new SendMediaGroupRequest(chatId, items)
            {
                DisableNotification = disableNotification,
                MessageThreadId = messageThreadId,
            },
            GroupJsonContext.Default.SendMediaGroupRequest,
            [.. parts],
            Generated<ApiResponse<BotMessage[]>>(),
            cancellationToken);
    }

    private static JsonTypeInfo<T> Generated<T>() => (JsonTypeInfo<T>)GeneratedJsonContext.Default.GetTypeInfo(typeof(T))!;

    private async Task<T> SendMultipartManyAsync<TRequest, T>(
        string method,
        TRequest payload,
        JsonTypeInfo<TRequest> requestType,
        (string Field, Stream Content, string FileName)[] files,
        JsonTypeInfo<ApiResponse<T>> responseType,
        CancellationToken token)
        where TRequest : class
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, MethodUri(method))
        {
            Content = BuildMultipart(payload, requestType, files),
        };

        return await ReadResponseAsync(request, responseType, token).ConfigureAwait(false);
    }

    private static MultipartFormDataContent BuildMultipart<TRequest>(
        TRequest payload,
        JsonTypeInfo<TRequest> requestType,
        (string Field, Stream Content, string FileName)[] files)
    {
        var form = new MultipartFormDataContent();
        var json = JsonSerializer.SerializeToElement(payload, requestType);
        var fileFields = files.Select(file => file.Field).ToHashSet(StringComparer.Ordinal);

        foreach (var property in json.EnumerateObject())
        {
            // A file field is the part itself; the record only carries a placeholder name for it.
            if (fileFields.Contains(property.Name))
            {
                continue;
            }

            if (property.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                continue;
            }

            var text = property.Value.ValueKind == JsonValueKind.String
                ? property.Value.GetString()!
                : property.Value.GetRawText();
            form.Add(new StringContent(text, Encoding.UTF8), property.Name);
        }

        foreach (var (field, content, fileName) in files)
        {
            var part = new StreamContent(new NonDisposingStream(content));
            part.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            form.Add(part, field, fileName);
        }

        return form;
    }
}

/// <summary>One album item whose bytes travel with the request instead of a <c>file_id</c>.</summary>
public sealed record BotMediaUpload(BotInputMedia Media, Stream Content, string FileName);
