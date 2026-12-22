using Telegram.Bot.Types;

namespace Cnet.Pipeline;

/// <summary>
/// Where an update goes after it has failed <see cref="CnetOptions.MaxUpdateAttempts"/> times.
/// If the sink is missing or fails, the leased update remains unacknowledged and can be redelivered.
/// </summary>
public interface IDeadLetterSink
{
    /// <summary>
    /// Records an update the runtime has given up on. Called with a leased update only, on the path
    /// where redelivery is enabled and the attempt cap has been reached.
    /// </summary>
    ValueTask WriteAsync(Update update, int attempts, CancellationToken cancellationToken = default);
}
