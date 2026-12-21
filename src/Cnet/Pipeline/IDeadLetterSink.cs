using Telegram.Bot.Types;

namespace Cnet.Pipeline;

/// <summary>
/// Where an update goes after it has failed <see cref="CnetOptions.MaxUpdateAttempts"/> times.
/// Without one, the runtime logs the dead-letter and acknowledges the update, so a permanently
/// failing update cannot be redelivered forever.
/// </summary>
public interface IDeadLetterSink
{
    /// <summary>
    /// Records an update the runtime has given up on. Called with a leased update only, on the path
    /// where redelivery is enabled and the attempt cap has been reached.
    /// </summary>
    ValueTask WriteAsync(Update update, int attempts, CancellationToken cancellationToken = default);
}
