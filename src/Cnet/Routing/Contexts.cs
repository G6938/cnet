using Cnet.Sessions;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;

namespace Cnet.Routing;

public class UpdateContext(Update update, CnetClient client, IServiceProvider services, CancellationToken cancellationToken)
{
    public Update Update { get; } = update;

    public CnetClient Client { get; } = client;

    public Telegram.Bot.ITelegramBotClient Bot => Client.Raw;

    public IServiceProvider Services => services is Pipeline.LazyUpdateScopes.DeferredServices deferred
        ? deferred.Services
        : services;

    public CancellationToken CancellationToken { get; } = cancellationToken;

    internal bool RetryOnFailure { get; set; }

    internal Session? CachedSession { get; set; }

    public long? FromId =>
        Update.Message?.From?.Id
        ?? Update.EditedMessage?.From?.Id
        ?? Update.CallbackQuery?.From.Id
        ?? Update.InlineQuery?.From.Id
        ?? Update.MyChatMember?.From.Id;

    public string? LanguageCode =>
        Update.Message?.From?.LanguageCode
        ?? Update.EditedMessage?.From?.LanguageCode
        ?? Update.CallbackQuery?.From.LanguageCode
        ?? Update.InlineQuery?.From.LanguageCode;

    public long? EffectiveChatId => ChatKey(Update);

    internal static long? ChatKey(Update update) =>
        update.Message?.Chat.Id
        ?? update.EditedMessage?.Chat.Id
        ?? update.CallbackQuery?.Message?.Chat.Id
        ?? update.MyChatMember?.Chat.Id
        ?? update.ChannelPost?.Chat.Id
        ?? update.EditedChannelPost?.Chat.Id
        ?? update.BusinessMessage?.Chat.Id
        ?? update.EditedBusinessMessage?.Chat.Id
        ?? update.DeletedBusinessMessages?.Chat.Id
        ?? update.ChatMember?.Chat.Id
        ?? update.ChatJoinRequest?.Chat.Id
        ?? update.MessageReaction?.Chat.Id
        ?? update.MessageReactionCount?.Chat.Id
        ?? update.ChatBoost?.Chat.Id
        ?? update.RemovedChatBoost?.Chat.Id;
}

public abstract class MessageContextBase : UpdateContext
{
    internal MessageContextBase(Update update, CnetClient client, IServiceProvider services, Message message, CancellationToken token)
        : base(update, client, services, token) => Message = message;

    protected MessageContextBase(UpdateContext inner, Message message)
        : base(
            (inner ?? throw new ArgumentNullException(nameof(inner))).Update,
            inner.Client,
            inner.Services,
            inner.CancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);

        Message = message;
        CachedSession = inner.CachedSession;
    }

    public Message Message { get; }

    public long ChatId => Message.Chat.Id;

    public long UserId => Message.From!.Id;

    public User From => Message.From!;

    public int MessageId => Message.Id;

    public string? Text => Message.Text ?? Message.Caption;

    public int? ReplyToMessageId => Message.ReplyToMessage?.MessageId;

    public Task<int> ReplyAsync(string text, ReplyMarkup? keyboard = null)
        => Client.SendTextAsync(ChatId, text, keyboard, cancellationToken: CancellationToken);

    public Task<int> ReplyQuotedAsync(string text, ReplyMarkup? keyboard = null)
        => Client.SendTextAsync(ChatId, text, keyboard, MessageId, cancellationToken: CancellationToken);

    public Task<int> ReplyWithPhotoAsync(string fileIdOrUrl, string? caption = null, ReplyMarkup? keyboard = null)
        => Client.SendPhotoAsync(ChatId, fileIdOrUrl, caption, keyboard, CancellationToken);

    public Task<int> ReplyWithDocumentAsync(string fileIdOrUrl, string? caption = null)
        => Client.SendDocumentAsync(ChatId, fileIdOrUrl, caption, CancellationToken);

    public Task<int> ReplyWithStickerAsync(string stickerFileId)
        => Client.SendStickerAsync(ChatId, stickerFileId, CancellationToken);

    public Task ReactAsync(string emoji = "\U0001F44D")
        => Client.ReactAsync(ChatId, MessageId, emoji, CancellationToken);

    public Task DeleteAsync()
        => Client.DeleteMessageAsync(ChatId, MessageId, CancellationToken);

    public Task<int> CopyToAsync(long chatId, int? replyToMessageId = null, InlineKeyboardMarkup? keyboard = null)
        => Client.CopyAsync(chatId, ChatId, MessageId, replyToMessageId, keyboard, CancellationToken);

    public Task<int> ForwardToAsync(long chatId)
        => Client.ForwardAsync(chatId, ChatId, MessageId, CancellationToken);

    public Task TypingAsync()
        => Client.SendChatActionAsync(ChatId, ChatAction.Typing, CancellationToken);
}

public sealed class CommandContext : MessageContextBase
{
    public CommandContext(UpdateContext inner, Message message, string command, string arguments)
        : base(inner, message) => (Command, Arguments) = (command, arguments);

    internal CommandContext(Update update, CnetClient client, IServiceProvider services,
        Message message, string command, string arguments, Func<CommandContext, Task> handler, CancellationToken token)
        : base(update, client, services, message, token)
        => (Command, Arguments, PreparedHandler) = (command, arguments, handler);

    internal Func<CommandContext, Task>? PreparedHandler { get; }

    public string Command { get; }

    public string Arguments { get; }
}

public sealed class MessageContext(UpdateContext inner, Message message)
    : MessageContextBase(inner, message);

public sealed class CallbackContext : UpdateContext
{
    private readonly string _data;
    private readonly int _prefixLength;
    private string? _payload;

    public CallbackContext(UpdateContext inner, CallbackQuery callbackQuery, string data, int prefixLength)
        : base(
            (inner ?? throw new ArgumentNullException(nameof(inner))).Update,
            inner.Client,
            inner.Services,
            inner.CancellationToken)
    {
        ArgumentNullException.ThrowIfNull(callbackQuery);
        ArgumentNullException.ThrowIfNull(data);

        CallbackQuery = callbackQuery;
        _data = data;
        _prefixLength = prefixLength;
        CachedSession = inner.CachedSession;
    }

    public CallbackContext(UpdateContext inner, CallbackQuery callbackQuery, string payload)
        : this(inner, callbackQuery, payload, 0)
    {
        _payload = payload;
    }

    public CallbackQuery CallbackQuery { get; }

    public string Data => CallbackQuery.Data ?? string.Empty;

    public string Payload => _payload ??= _data[_prefixLength..];

    public long UserId => CallbackQuery.From.Id;

    public User From => CallbackQuery.From;

    public long? ChatId => CallbackQuery.Message?.Chat.Id;

    public int? MessageId => CallbackQuery.Message?.MessageId;

    public Task AnswerAsync(string? text = null, bool showAlert = false)
        => Client.AnswerCallbackAsync(CallbackQuery.Id, text, showAlert, CancellationToken);

    public Task AlertAsync(string text)
        => AnswerAsync(text, showAlert: true);

    public Task EditTextAsync(string text, InlineKeyboardMarkup? keyboard = null)
        => Client.EditTextAsync(RequireChatId(), RequireMessageId(), text, keyboard, cancellationToken: CancellationToken);

    public Task DeleteMessageAsync()
        => Client.DeleteMessageAsync(RequireChatId(), RequireMessageId(), CancellationToken);

    public Task<int> ReplyAsync(string text, ReplyMarkup? keyboard = null)
        => Client.SendTextAsync(ChatId ?? UserId, text, keyboard, cancellationToken: CancellationToken);

    private long RequireChatId()
        => ChatId ?? throw new InvalidOperationException("The callback has no accessible message to act on.");

    private int RequireMessageId()
        => MessageId ?? throw new InvalidOperationException("The callback has no accessible message to act on.");
}
