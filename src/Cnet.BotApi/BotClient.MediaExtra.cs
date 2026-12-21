using System.Text.Json.Serialization;

namespace Cnet.BotApi;

/// <summary>
/// Video, audio, voice and animation sends. Same shape as <c>sendPhoto</c>: a file reference or a
/// seekable stream, plus a caption and the shared send options.
/// </summary>
public sealed partial class BotClient
{
    public Task<BotMessage> SendVideoAsync(
        BotChatId chatId,
        string video,
        string? caption = null,
        SendMessageOptions? options = null,
        CancellationToken cancellationToken = default)
        => SendAsync(
            "sendVideo",
            new VideoRequest(chatId, video)
            {
                Caption = caption,
                ParseMode = options?.ParseMode,
                ReplyMarkup = options?.ReplyMarkup,
                ReplyParameters = options?.ReplyParameters,
                DisableNotification = options?.DisableNotification,
                MessageThreadId = options?.MessageThreadId,
            },
            MediaJsonContext.Default.VideoRequest,
            BotJsonContext.Default.ApiResponseBotMessage,
            cancellationToken);

    public Task<BotMessage> SendVideoAsync(
        BotChatId chatId,
        Stream video,
        string fileName,
        string? caption = null,
        SendMessageOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        RequireUpload(video, nameof(video));
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        return SendMultipartAsync(
            "sendVideo",
            new VideoRequest(chatId, fileName)
            {
                Caption = caption,
                ParseMode = options?.ParseMode,
                ReplyMarkup = options?.ReplyMarkup,
                ReplyParameters = options?.ReplyParameters,
                DisableNotification = options?.DisableNotification,
                MessageThreadId = options?.MessageThreadId,
            },
            MediaJsonContext.Default.VideoRequest,
            video,
            "video",
            fileName,
            BotJsonContext.Default.ApiResponseBotMessage,
            cancellationToken);
    }

    public Task<BotMessage> SendAudioAsync(
        BotChatId chatId,
        string audio,
        string? caption = null,
        SendMessageOptions? options = null,
        CancellationToken cancellationToken = default)
        => SendAsync(
            "sendAudio",
            new AudioRequest(chatId, audio)
            {
                Caption = caption,
                ParseMode = options?.ParseMode,
                ReplyMarkup = options?.ReplyMarkup,
                ReplyParameters = options?.ReplyParameters,
                DisableNotification = options?.DisableNotification,
                MessageThreadId = options?.MessageThreadId,
            },
            MediaJsonContext.Default.AudioRequest,
            BotJsonContext.Default.ApiResponseBotMessage,
            cancellationToken);

    public Task<BotMessage> SendAudioAsync(
        BotChatId chatId,
        Stream audio,
        string fileName,
        string? caption = null,
        SendMessageOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        RequireUpload(audio, nameof(audio));
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        return SendMultipartAsync(
            "sendAudio",
            new AudioRequest(chatId, fileName)
            {
                Caption = caption,
                ParseMode = options?.ParseMode,
                ReplyMarkup = options?.ReplyMarkup,
                ReplyParameters = options?.ReplyParameters,
                DisableNotification = options?.DisableNotification,
                MessageThreadId = options?.MessageThreadId,
            },
            MediaJsonContext.Default.AudioRequest,
            audio,
            "audio",
            fileName,
            BotJsonContext.Default.ApiResponseBotMessage,
            cancellationToken);
    }

    public Task<BotMessage> SendVoiceAsync(
        BotChatId chatId,
        string voice,
        string? caption = null,
        SendMessageOptions? options = null,
        CancellationToken cancellationToken = default)
        => SendAsync(
            "sendVoice",
            new VoiceRequest(chatId, voice)
            {
                Caption = caption,
                ParseMode = options?.ParseMode,
                ReplyMarkup = options?.ReplyMarkup,
                ReplyParameters = options?.ReplyParameters,
                DisableNotification = options?.DisableNotification,
                MessageThreadId = options?.MessageThreadId,
            },
            MediaJsonContext.Default.VoiceRequest,
            BotJsonContext.Default.ApiResponseBotMessage,
            cancellationToken);

    public Task<BotMessage> SendVoiceAsync(
        BotChatId chatId,
        Stream voice,
        string fileName,
        string? caption = null,
        SendMessageOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        RequireUpload(voice, nameof(voice));
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        return SendMultipartAsync(
            "sendVoice",
            new VoiceRequest(chatId, fileName)
            {
                Caption = caption,
                ParseMode = options?.ParseMode,
                ReplyMarkup = options?.ReplyMarkup,
                ReplyParameters = options?.ReplyParameters,
                DisableNotification = options?.DisableNotification,
                MessageThreadId = options?.MessageThreadId,
            },
            MediaJsonContext.Default.VoiceRequest,
            voice,
            "voice",
            fileName,
            BotJsonContext.Default.ApiResponseBotMessage,
            cancellationToken);
    }

    public Task<BotMessage> SendAnimationAsync(
        BotChatId chatId,
        string animation,
        string? caption = null,
        SendMessageOptions? options = null,
        CancellationToken cancellationToken = default)
        => SendAsync(
            "sendAnimation",
            new AnimationRequest(chatId, animation)
            {
                Caption = caption,
                ParseMode = options?.ParseMode,
                ReplyMarkup = options?.ReplyMarkup,
                ReplyParameters = options?.ReplyParameters,
                DisableNotification = options?.DisableNotification,
                MessageThreadId = options?.MessageThreadId,
            },
            MediaJsonContext.Default.AnimationRequest,
            BotJsonContext.Default.ApiResponseBotMessage,
            cancellationToken);

    public Task<BotMessage> SendAnimationAsync(
        BotChatId chatId,
        Stream animation,
        string fileName,
        string? caption = null,
        SendMessageOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        RequireUpload(animation, nameof(animation));
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        return SendMultipartAsync(
            "sendAnimation",
            new AnimationRequest(chatId, fileName)
            {
                Caption = caption,
                ParseMode = options?.ParseMode,
                ReplyMarkup = options?.ReplyMarkup,
                ReplyParameters = options?.ReplyParameters,
                DisableNotification = options?.DisableNotification,
                MessageThreadId = options?.MessageThreadId,
            },
            MediaJsonContext.Default.AnimationRequest,
            animation,
            "animation",
            fileName,
            BotJsonContext.Default.ApiResponseBotMessage,
            cancellationToken);
    }
}

internal sealed record VideoRequest(BotChatId ChatId, string Video)
{
    public string? Caption { get; init; }

    public string? ParseMode { get; init; }

    public BotReplyMarkup? ReplyMarkup { get; init; }

    public BotReplyParameters? ReplyParameters { get; init; }

    public bool? DisableNotification { get; init; }

    public int? MessageThreadId { get; init; }
}

internal sealed record AudioRequest(BotChatId ChatId, string Audio)
{
    public string? Caption { get; init; }

    public string? ParseMode { get; init; }

    public BotReplyMarkup? ReplyMarkup { get; init; }

    public BotReplyParameters? ReplyParameters { get; init; }

    public bool? DisableNotification { get; init; }

    public int? MessageThreadId { get; init; }
}

internal sealed record VoiceRequest(BotChatId ChatId, string Voice)
{
    public string? Caption { get; init; }

    public string? ParseMode { get; init; }

    public BotReplyMarkup? ReplyMarkup { get; init; }

    public BotReplyParameters? ReplyParameters { get; init; }

    public bool? DisableNotification { get; init; }

    public int? MessageThreadId { get; init; }
}

internal sealed record AnimationRequest(BotChatId ChatId, string Animation)
{
    public string? Caption { get; init; }

    public string? ParseMode { get; init; }

    public BotReplyMarkup? ReplyMarkup { get; init; }

    public BotReplyParameters? ReplyParameters { get; init; }

    public bool? DisableNotification { get; init; }

    public int? MessageThreadId { get; init; }
}
