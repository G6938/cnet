using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Cnet.BotApi;

/// <summary>
/// Multipart sends. Telegram needs a multipart body when the file is bytes rather than a
/// <c>file_id</c> or URL: the file goes in a named part and every other parameter becomes a string
/// part, with objects (<c>reply_markup</c>) serialised as JSON text.
/// </summary>
public sealed partial class BotClient
{
    public Task<BotMessage> SendPhotoAsync(
        BotChatId chatId,
        Stream photo,
        string fileName,
        string? caption = null,
        SendMessageOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        RequireUpload(photo, nameof(photo));
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        return SendMultipartAsync(
            "sendPhoto",
            new SendPhotoRequest(chatId, fileName)
            {
                Caption = caption,
                ParseMode = options?.ParseMode,
                ReplyMarkup = options?.ReplyMarkup,
                ReplyParameters = options?.ReplyParameters,
                DisableNotification = options?.DisableNotification,
                MessageThreadId = options?.MessageThreadId,
            },
            MediaJsonContext.Default.SendPhotoRequest,
            photo,
            "photo",
            fileName,
            BotJsonContext.Default.ApiResponseBotMessage,
            cancellationToken);
    }

    public Task<BotMessage> SendDocumentAsync(
        BotChatId chatId,
        Stream document,
        string fileName,
        string? caption = null,
        SendMessageOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        RequireUpload(document, nameof(document));
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        return SendMultipartAsync(
            "sendDocument",
            new SendDocumentRequest(chatId, fileName)
            {
                Caption = caption,
                ParseMode = options?.ParseMode,
                ReplyMarkup = options?.ReplyMarkup,
                ReplyParameters = options?.ReplyParameters,
                DisableNotification = options?.DisableNotification,
                MessageThreadId = options?.MessageThreadId,
            },
            MediaJsonContext.Default.SendDocumentRequest,
            document,
            "document",
            fileName,
            BotJsonContext.Default.ApiResponseBotMessage,
            cancellationToken);
    }

    public Task<BotMessage> SendStickerAsync(
        BotChatId chatId,
        Stream sticker,
        string fileName,
        SendMessageOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        RequireUpload(sticker, nameof(sticker));
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        return SendMultipartAsync(
            "sendSticker",
            new SendStickerRequest(chatId, fileName)
            {
                ReplyMarkup = options?.ReplyMarkup,
                ReplyParameters = options?.ReplyParameters,
                DisableNotification = options?.DisableNotification,
                MessageThreadId = options?.MessageThreadId,
            },
            MediaJsonContext.Default.SendStickerRequest,
            sticker,
            "sticker",
            fileName,
            BotJsonContext.Default.ApiResponseBotMessage,
            cancellationToken);
    }

    /// <summary>A stream is re-read on a retry, so a one-shot stream cannot be sent reliably.</summary>
    private static void RequireUpload(Stream stream, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead)
        {
            throw new ArgumentException("The upload stream must be readable.", parameterName);
        }

        if (!stream.CanSeek)
        {
            throw new ArgumentException("The upload stream must be seekable, because a retried request re-reads it.", parameterName);
        }
    }

    private async Task<T> SendMultipartAsync<TRequest, T>(
        string method,
        TRequest payload,
        JsonTypeInfo<TRequest> requestType,
        Stream content,
        string fileField,
        string fileName,
        JsonTypeInfo<ApiResponse<T>> responseType,
        CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, MethodUri(method)) { Content = BuildMultipart(payload, requestType, content, fileField, fileName) };
        return await ReadResponseAsync(request, responseType, token).ConfigureAwait(false);
    }

    private static MultipartFormDataContent BuildMultipart<TRequest>(
        TRequest payload,
        JsonTypeInfo<TRequest> requestType,
        Stream content,
        string fileField,
        string fileName)
        => BuildMultipart(JsonSerializer.SerializeToElement(payload, requestType), content, fileField, fileName);

    private static MultipartFormDataContent BuildMultipart(
        JsonElement json,
        Stream content,
        string fileField,
        string fileName)
    {
        var form = new MultipartFormDataContent();

        foreach (var property in json.EnumerateObject())
        {
            // The file field is the part itself; sending the record's placeholder string as well
            // would put the field name on the wire twice.
            if (property.Name == fileField)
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

        var filePart = new StreamContent(new NonDisposingStream(content));
        filePart.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(filePart, fileField, fileName);
        return form;
    }
}
