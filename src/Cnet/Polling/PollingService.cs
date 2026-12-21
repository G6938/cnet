using Cnet.Pipeline;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Telegram.Bot;
using Telegram.Bot.Exceptions;

namespace Cnet.Polling;

public sealed class PollingService(
    CnetClient client,
    IUpdateChannel channel,
    IOptions<CnetOptions> options,
    ILogger<PollingService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        logger.PollingStarted();
        try
        {
            await RunPollingAsync(stoppingToken).ConfigureAwait(false);
        }
        finally
        {
            logger.PollingStopped();
        }
    }

    private async Task RunPollingAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        var offset = 0;
        var retryDelay = TimeSpan.FromSeconds(1);

        try
        {
            await client.Raw.DeleteWebhook(settings.DropPendingUpdates, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception exception)
        {
            logger.PollingCycleFailed(exception.GetType().Name);
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var updates = await client.Raw.GetUpdates(
                    offset,
                    limit: 100,
                    timeout: settings.PollingTimeoutSeconds,
                    allowedUpdates: settings.AllowedUpdates,
                    cancellationToken: stoppingToken).ConfigureAwait(false);

                retryDelay = TimeSpan.FromSeconds(1);

                foreach (var update in updates)
                {
                    await channel.EnqueueAsync(update, stoppingToken).ConfigureAwait(false);
                    offset = Math.Max(offset, update.Id + 1);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (ApiRequestException exception) when (exception.Parameters?.RetryAfter is int retryAfter)
            {
                logger.PollingCycleFailed(exception.GetType().Name);
                if (!await DelayAsync(RetryExecutor.RetryAfterDelay(Math.Max(1, retryAfter)), stoppingToken).ConfigureAwait(false))
                {
                    return;
                }
            }
            catch (Exception exception)
            {
                logger.PollingCycleFailed(exception.GetType().Name);
                if (!await DelayAsync(retryDelay, stoppingToken).ConfigureAwait(false))
                {
                    return;
                }

                retryDelay = TimeSpan.FromSeconds(Math.Min(30, retryDelay.TotalSeconds * 2));
            }
        }
    }

    private static async Task<bool> DelayAsync(TimeSpan delay, CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(delay, stoppingToken).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return false;
        }
    }
}

internal static partial class PollingServiceLog
{
    [LoggerMessage(EventId = 2000, EventName = "PollingStarted", Level = LogLevel.Information, Message = "Polling started")]
    internal static partial void PollingStarted(this ILogger logger);

    [LoggerMessage(EventId = 2001, EventName = "PollingFailed", Level = LogLevel.Warning, Message = "Polling failed with {ErrorType}")]
    internal static partial void PollingCycleFailed(this ILogger logger, string errorType);

    [LoggerMessage(EventId = 2002, EventName = "PollingStopped", Level = LogLevel.Information, Message = "Polling stopped")]
    internal static partial void PollingStopped(this ILogger logger);
}
