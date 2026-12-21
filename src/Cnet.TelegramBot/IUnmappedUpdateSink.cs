using Cnet.BotApi;

namespace Cnet.TelegramBot;

/// <summary>
/// Where an update kind the polling path cannot convert is kept instead of being dropped. The adapter
/// hands over the engine's own parse of the update, so the documented kind and every field survive for
/// whatever processes it later — a table, a queue, a second bot on Telegram.Bot's transport.
/// </summary>
public interface IUnmappedUpdateSink
{
    /// <summary>Records an update the adapter could not convert, with the documented kind that defeated it.</summary>
    ValueTask WriteAsync(BotUpdate update, string kind, CancellationToken cancellationToken = default);
}
