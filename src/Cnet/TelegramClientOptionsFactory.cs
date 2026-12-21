using Telegram.Bot;

namespace Cnet;

/// <summary>
/// Builds the transport options for <see cref="TelegramBotClient"/>. Kept in one place (and visible to
/// tests) because the retry policy has to be decided exactly once; see <see cref="CnetOptions.Retry429InTransport"/>.
/// </summary>
internal static class TelegramClientOptionsFactory
{
    private const int TransportRetryCount = 3;
    private const int TransportRetryThresholdSeconds = 60;

    public static TelegramBotClientOptions Create(CnetOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        return new TelegramBotClientOptions(options.BotToken, options.ApiBaseUrl)
        {
            RetryCount = options.Retry429InTransport ? TransportRetryCount : 1,
            RetryThreshold = options.Retry429InTransport ? TransportRetryThresholdSeconds : 0,
        };
    }
}
