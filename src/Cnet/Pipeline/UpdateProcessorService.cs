using System.Collections.Concurrent;
using System.Diagnostics;
using Cnet.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Telegram.Bot.Types;

namespace Cnet.Pipeline;

public sealed partial class UpdateProcessorService(
    IUpdateChannel channel,
    IServiceScopeFactory scopeFactory,
    IOptions<CnetOptions> options,
    ILogger<UpdateProcessorService> logger,
    LazyUpdateScopes? lazyScopes = null,
    IDeadLetterSink? deadLetters = null) : BackgroundService
{
    /// <summary>Kept for callers built against 1.8, where there was no dead-letter sink.</summary>
    public UpdateProcessorService(
        IUpdateChannel channel,
        IServiceScopeFactory scopeFactory,
        IOptions<CnetOptions> options,
        ILogger<UpdateProcessorService> logger,
        LazyUpdateScopes? lazyScopes)
        : this(channel, scopeFactory, options, logger, lazyScopes, null)
    {
    }

    private readonly ConcurrentDictionary<int, int> _attempts = new();

    private int MaxAttempts => Math.Max(1, options.Value.MaxUpdateAttempts);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();

        if (options.Value.RetryFailedLeasedUpdates && !channel.ReportsAttempts)
        {
            // The cap still applies, but only inside this process: a restart or a second replica
            // starts counting from zero. Saying so beats discovering it during an incident.
            logger.AttemptCountIsLocal(channel.GetType().Name);
        }

        if (options.Value.OrderByChat)
        {
            await RunOrderedAsync(stoppingToken).ConfigureAwait(false);
            return;
        }

        var workers = new Task[options.Value.WorkerConcurrency];
        for (var i = 0; i < workers.Length; i++)
        {
            workers[i] = ConsumeAsync(stoppingToken);
        }

        await Task.WhenAll(workers).ConfigureAwait(false);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        channel.Complete();
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task ConsumeAsync(CancellationToken stoppingToken)
    {
        while (await ReadWorkAsync(stoppingToken).ConfigureAwait(false) is { } work)
        {
            await ProcessWorkAsync(work.Update, work.Lease, stoppingToken).ConfigureAwait(false);
        }
    }

    private async ValueTask<Work?> ReadWorkAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                UpdateLease? lease = null;
                Update? update;
                if (channel is IUpdateSource source)
                {
                    update = await source.ReadAsync(token).ConfigureAwait(false);
                }
                else
                {
                    lease = await channel.DequeueAsync(token).ConfigureAwait(false);
                    update = lease?.Update;
                }

                return update is null ? null : new Work(update, lease,
                    options.Value.OrderByChat ? UpdateContext.ChatKey(update) : null);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.UpdateReadFailed(exception);
                await DelayAsync(token).ConfigureAwait(false);
            }
        }

        return null;
    }

    private async Task ProcessWorkAsync(Update update, UpdateLease? lease, CancellationToken token)
    {
        if (!await ProcessAsync(update, lease is not null && options.Value.RetryFailedLeasedUpdates, token).ConfigureAwait(false))
        {
            await HandleFailureAsync(update, lease, token).ConfigureAwait(false);
            return;
        }

        _attempts.TryRemove(update.Id, out _);

        if (lease is not null)
        {
            try
            {
                await lease.CompleteAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                logger.UpdateAckFailed(exception, update.Id);
            }
        }
    }

    /// <summary>
    /// A failure either leaves the lease open for redelivery or, once the attempt cap is reached,
    /// hands the update to the dead-letter sink and only then acknowledges it. The acknowledgement is
    /// the point of no return, so it happens **after** the handoff succeeds: with no sink, or with a
    /// sink that throws, the update stays in the queue and keeps failing loudly instead of vanishing.
    /// </summary>
    private async Task HandleFailureAsync(Update update, UpdateLease? lease, CancellationToken token)
    {
        if (lease is null)
        {
            await DelayAsync(token).ConfigureAwait(false);
            return;
        }

        // A channel that counts deliveries itself (Redis) is the authority; the in-process map only
        // covers channels that do not, and it cannot see another replica.
        var attempts = lease.Attempts > 0
            ? lease.Attempts
            : _attempts.AddOrUpdate(update.Id, 1, (_, seen) => seen + 1);

        if (attempts < MaxAttempts)
        {
            await DelayAsync(token).ConfigureAwait(false);
            return;
        }

        if (deadLetters is null)
        {
            logger.DeadLetterSinkMissing(update.Id, attempts);
            await DelayAsync(token).ConfigureAwait(false);
            return;
        }

        try
        {
            await deadLetters
                .WriteAsync(update, attempts, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            logger.DeadLetterSinkFailed(exception, update.Id);
            await DelayAsync(token).ConfigureAwait(false);
            return;
        }

        _attempts.TryRemove(update.Id, out _);
        logger.UpdateDeadLettered(update.Id, attempts);

        try
        {
            await lease.CompleteAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            logger.UpdateAckFailed(exception, update.Id);
        }
    }

    private async Task<bool> ProcessAsync(Update update, bool retryOnFailure, CancellationToken stoppingToken)
    {
        using var activity = CnetDiagnostics.StartUpdateActivity(update);
        try
        {
            if (lazyScopes is not null)
            {
                await using var deferred = lazyScopes.Open();
                return await DispatchAsync(update, lazyScopes.Client, deferred, activity, retryOnFailure, stoppingToken).ConfigureAwait(false);
            }

            await using var scope = scopeFactory.CreateAsyncScope();
            var services = scope.ServiceProvider;
            return await DispatchAsync(update, services.GetRequiredService<CnetClient>(), services, activity, retryOnFailure, stoppingToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            activity?.SetStatus(ActivityStatusCode.Error, "cancelled");
            return false;
        }
        catch (Exception exception)
        {
            activity?.SetStatus(ActivityStatusCode.Error, exception.Message);
            logger.UpdateProcessingFailed(exception, update.Id);
            return false;
        }
    }

    private async Task<bool> DispatchAsync(Update update, CnetClient client, IServiceProvider services,
        Activity? activity, bool retryOnFailure, CancellationToken token)
    {
        UpdateContext? context = null;
        try
        {
            var pipeline = lazyScopes?.Pipeline ?? services.GetRequiredService<UpdatePipeline>();
            context = pipeline.CreateContext(update, client, services, token);
            context.RetryOnFailure = retryOnFailure;
            await pipeline.ExecuteAsync(context).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            activity?.SetStatus(ActivityStatusCode.Error, exception.Message);
            logger.UpdateProcessingFailed(exception, update.Id);
            context ??= new UpdateContext(update, client, services, token);
            await InvokeErrorHandlersAsync(services, exception, context).ConfigureAwait(false);
            return !retryOnFailure;
        }
    }

    private async Task InvokeErrorHandlersAsync(IServiceProvider services, Exception exception, UpdateContext context)
    {
        var handlers = services.GetService<IOptions<ErrorHandlers>>()?.Value.Handlers;
        if (handlers is not { Count: > 0 })
        {
            return;
        }

        var errorContext = new ErrorContext(exception, context);
        foreach (var handler in handlers)
        {
            try
            {
                await handler(errorContext).ConfigureAwait(false);
            }
            catch (Exception handlerException)
            {
                logger.ErrorHandlerFailed(handlerException);
            }
        }
    }

    private static async Task<bool> DelayAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(200, stoppingToken).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return false;
        }
    }
}

internal static partial class UpdateProcessorServiceLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "Processing failed for update {UpdateId}")]
    internal static partial void UpdateProcessingFailed(this ILogger logger, Exception exception, int updateId);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "A registered error handler threw")]
    internal static partial void ErrorHandlerFailed(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 3, Level = LogLevel.Error, Message = "Reading an update failed")]
    internal static partial void UpdateReadFailed(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 4, Level = LogLevel.Error, Message = "Acknowledging update {UpdateId} failed")]
    internal static partial void UpdateAckFailed(this ILogger logger, Exception exception, int updateId);

    [LoggerMessage(EventId = 5, Level = LogLevel.Error, Message = "Update {UpdateId} failed {Attempts} times and was dead-lettered")]
    internal static partial void UpdateDeadLettered(this ILogger logger, int updateId, int attempts);

    [LoggerMessage(EventId = 6, Level = LogLevel.Error, Message = "The dead-letter sink failed for update {UpdateId}; the update stays in the queue")]
    internal static partial void DeadLetterSinkFailed(this ILogger logger, Exception exception, int updateId);

    [LoggerMessage(EventId = 7, Level = LogLevel.Error, Message = "Update {UpdateId} failed {Attempts} times and no IDeadLetterSink is registered; it stays in the queue instead of being dropped")]
    internal static partial void DeadLetterSinkMissing(this ILogger logger, int updateId, int attempts);

    [LoggerMessage(EventId = 8, Level = LogLevel.Warning, Message = "Channel {Channel} does not count deliveries, so MaxUpdateAttempts is per process and resets on restart")]
    internal static partial void AttemptCountIsLocal(this ILogger logger, string channel);
}
