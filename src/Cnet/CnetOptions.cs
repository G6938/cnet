using Telegram.Bot.Types.Enums;

namespace Cnet;

public sealed class CnetOptions
{
    public string BotToken { get; set; } = string.Empty;

    public string? ApiBaseUrl { get; set; }

    /// <summary>
    /// Which client the runtime talks to. <see cref="CnetTransport.TelegramBot"/> is the default and
    /// needs nothing else; <see cref="CnetTransport.CnetEngine"/> requires the `cnet.telegrambot`
    /// package (call <c>UseCnetTransport()</c>) and otherwise fails at startup instead of at the first
    /// update.
    /// </summary>
    public CnetTransport Transport { get; set; }

    public int UpdateQueueCapacity { get; set; } = 10000;

    internal bool OrderByChat { get; set; }

    /// <summary>
    /// Redeliver an update whose handler threw, by leaving its lease open. Redelivery alone has no
    /// end, so <see cref="MaxUpdateAttempts"/> bounds it.
    /// </summary>
    public bool RetryFailedLeasedUpdates { get; set; }

    /// <summary>
    /// How many times an update may be handled before it is dead-lettered instead of redelivered.
    /// Only consulted when <see cref="RetryFailedLeasedUpdates"/> is on; without a bound, one
    /// permanently failing update is reclaimed by the queue forever and starves the worker.
    /// </summary>
    public int MaxUpdateAttempts { get; set; } = 5;

    public int WorkerConcurrency { get; set; } = 8;

    public int MaxSendAttempts { get; set; } = 3;

    /// <summary>
    /// Let <c>Telegram.Bot</c> retry 429 responses inside the transport as well. Off by default so a
    /// single retry policy applies: when both layers retry, one rate-limited send turns into
    /// <c>MaxSendAttempts × transport attempts</c> HTTP requests (9 with the defaults) and the
    /// effective <c>retry_after</c> wait is multiplied too.
    /// </summary>
    public bool Retry429InTransport { get; set; }

    public int PollingTimeoutSeconds { get; set; } = 50;

    public UpdateType[]? AllowedUpdates { get; set; }

    public bool DropPendingUpdates { get; set; }

    public bool EnableOutboundThrottle { get; set; } = true;

    public int OutboundGlobalPerSecond { get; set; } = 30;

    public int OutboundPerChatIntervalMilliseconds { get; set; } = 1000;

    public int AlbumFlushDelayMilliseconds { get; set; } = 1500;
}

public enum CnetTransport
{
    /// <summary>The current default: Telegram.Bot 22.x behind <c>ITelegramBotClient</c>.</summary>
    TelegramBot = 0,

    /// <summary>The cnet engine (<c>Cnet.BotApi</c>) behind the same seam.</summary>
    CnetEngine = 1,
}
