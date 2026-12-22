using System.Collections.Concurrent;
using System.Text.Json;
using Cnet.Pipeline;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using Telegram.Bot;
using Telegram.Bot.Types;

namespace Cnet.Redis;

public sealed class RedisUpdateChannel : IUpdateChannel, IDisposable
{
    private const string PayloadField = "u";
    private const int ReadBatchSize = 32;
    private const int PendingPageSize = 64;

    private readonly IConnectionMultiplexer _connection;
    private readonly CnetRedisOptions _options;
    private readonly ILogger<RedisUpdateChannel> _logger;
    private readonly string _consumerName;
    private readonly ConcurrentQueue<(RedisValue Id, Update Update)> _buffer = new();
    private readonly SemaphoreSlim _fetchGate = new(1, 1);
    private volatile bool _groupReady;
    private long _sinceLastClaim;

    public RedisUpdateChannel(
        IConnectionMultiplexer connection,
        IOptions<CnetRedisOptions> options,
        ILogger<RedisUpdateChannel> logger)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        _connection = connection;
        _options = options.Value;
        _logger = logger;
        _consumerName = "c-" + Guid.NewGuid().ToString("N")[..8];
        _sinceLastClaim = Environment.TickCount64 - (long)_options.PendingClaimIdle.TotalMilliseconds;
    }

    public async ValueTask EnqueueAsync(Update update, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);
        cancellationToken.ThrowIfCancellationRequested();

        var payload = RedisPayloads.WriteUpdate(update);

        await _connection.GetDatabase().StreamAddAsync(
            _options.StreamName,
            [new NameValueEntry(PayloadField, payload)],
            maxLength: _options.StreamMaxLength,
            useApproximateMaxLength: true).ConfigureAwait(false);
    }

    public async ValueTask<UpdateLease?> DequeueAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            if (!await EnsureGroupAsync(cancellationToken).ConfigureAwait(false))
            {
                if (!await DelayAsync(cancellationToken).ConfigureAwait(false))
                {
                    return null;
                }

                continue;
            }

            if (_buffer.TryDequeue(out var entry))
            {
                return await CreateLeaseAsync(entry).ConfigureAwait(false);
            }

            await FillBufferAsync(cancellationToken).ConfigureAwait(false);

            if (_buffer.TryDequeue(out entry))
            {
                return await CreateLeaseAsync(entry).ConfigureAwait(false);
            }

            if (!await DelayAsync(cancellationToken).ConfigureAwait(false))
            {
                return null;
            }
        }

        return null;
    }

    /// <summary>Deliveries are counted in Redis beside the stream, so the cap is shared and durable.</summary>
    public bool ReportsAttempts => true;

    public void Complete()
    {
    }

    public void Dispose() => _fetchGate.Dispose();

    private async ValueTask<UpdateLease> CreateLeaseAsync((RedisValue Id, Update Update) entry)
    {
        var attempts = await CountDeliveryAsync(entry.Id).ConfigureAwait(false);
        return new UpdateLease(entry.Update, _ => AcknowledgeAsync(entry.Id), attempts);
    }

    /// <summary>
    /// Counts this delivery so the attempt cap survives a restart and holds across replicas: the
    /// counter lives beside the stream, not in a worker's memory.
    /// </summary>
    private async ValueTask<int> CountDeliveryAsync(RedisValue entryId)
    {
        try
        {
            var database = _connection.GetDatabase();
            var key = DeliveryKey(entryId);
            // INCR first, then refresh the lifetime: a counter that outlives a restart must also
            // outlive a slow retry loop, so every delivery pushes the expiry out again.
            var attempts = await database.StringIncrementAsync(key).ConfigureAwait(false);
            await database.KeyExpireAsync(key, _options.AttemptLifetime).ConfigureAwait(false);

            return (int)attempts;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // A counter that cannot be written must not stop delivery; the processor falls back to
            // counting in memory, which is what this path would have done anyway.
            _logger.DeliveryCountFailed(exception);
            return 0;
        }
    }

    private RedisKey DeliveryKey(RedisValue entryId) => $"{_options.KeyPrefix}:attempt:{entryId}";

    private async Task<bool> EnsureGroupAsync(CancellationToken cancellationToken)
    {
        if (_groupReady)
        {
            return true;
        }

        try
        {
            await _connection.GetDatabase().StreamCreateConsumerGroupAsync(
                _options.StreamName,
                _options.ConsumerGroup,
                StreamPosition.Beginning,
                createStream: true).ConfigureAwait(false);
        }
        catch (RedisException exception) when (exception.Message.Contains("BUSYGROUP", StringComparison.Ordinal))
        {
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception exception)
        {
            _logger.StreamGroupFailed(exception);
            return false;
        }

        _groupReady = true;
        return true;
    }

    private async Task FillBufferAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _fetchGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        try
        {
            if (!_buffer.IsEmpty)
            {
                return;
            }

            await ClaimStalePendingAsync().ConfigureAwait(false);

            var database = _connection.GetDatabase();
            StreamEntry[] entries;
            try
            {
                entries = await database.StreamReadGroupAsync(
                    _options.StreamName,
                    _options.ConsumerGroup,
                    _consumerName,
                    StreamPosition.NewMessages,
                    count: ReadBatchSize).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _logger.StreamReadFailed(exception);
                return;
            }

            await BufferEntriesAsync(entries).ConfigureAwait(false);
        }
        finally
        {
            _fetchGate.Release();
        }
    }

    private async Task ClaimStalePendingAsync()
    {
        var now = Environment.TickCount64;
        var last = Interlocked.Read(ref _sinceLastClaim);
        if (now - last < _options.PendingClaimIdle.TotalMilliseconds)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _sinceLastClaim, now, last) != last)
        {
            return;
        }

        try
        {
            var database = _connection.GetDatabase();
            var idleMilliseconds = (long)_options.PendingClaimIdle.TotalMilliseconds;
            RedisValue? minId = null;

            while (true)
            {
                var pending = await database.StreamPendingMessagesAsync(
                    _options.StreamName,
                    _options.ConsumerGroup,
                    PendingPageSize,
                    RedisValue.Null,
                    minId,
                    null).ConfigureAwait(false);

                if (pending.Length == 0)
                {
                    return;
                }

                var stale = new List<RedisValue>();
                var skipId = minId;
                foreach (var message in pending)
                {
                    if (skipId is { } id && message.MessageId == id)
                    {
                        skipId = null;
                        continue;
                    }

                    skipId = null;
                    if (message.ConsumerName != (RedisValue)_consumerName
                        && message.IdleTimeInMilliseconds >= idleMilliseconds)
                    {
                        stale.Add(message.MessageId);
                    }
                }

                if (stale.Count > 0)
                {
                    var claimed = await database.StreamClaimAsync(
                        _options.StreamName,
                        _options.ConsumerGroup,
                        _consumerName,
                        idleMilliseconds,
                        [.. stale]).ConfigureAwait(false);

                    await BufferEntriesAsync(claimed).ConfigureAwait(false);
                }

                if (pending.Length < PendingPageSize)
                {
                    return;
                }

                var nextMinId = pending[^1].MessageId;
                if (minId is { } previous && nextMinId == previous)
                {
                    return;
                }

                minId = nextMinId;
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.StreamClaimFailed(exception);
        }
    }

    private async Task BufferEntriesAsync(StreamEntry[] entries)
    {
        foreach (var entry in entries)
        {
            var payload = entry[PayloadField];
            if (payload.IsNullOrEmpty)
            {
                await AcknowledgeAsync(entry.Id).ConfigureAwait(false);
                continue;
            }

            if (!RedisPayloads.TryReadUpdate(payload.ToString(), out var update, out var legacy) || update is null)
            {
                _logger.StreamPayloadInvalid();
                await AcknowledgeAsync(entry.Id).ConfigureAwait(false);
                continue;
            }

            if (legacy)
            {
                // Pre-1.8 payloads stay readable; the counter is the upgrade signal to watch.
                _logger.StreamLegacyPayload();
            }

            _buffer.Enqueue((entry.Id, update));
        }
    }

    private async ValueTask AcknowledgeAsync(RedisValue entryId)
    {
        try
        {
            var database = _connection.GetDatabase();
            await database
                .StreamAcknowledgeAsync(_options.StreamName, _options.ConsumerGroup, entryId)
                .ConfigureAwait(false);

            // The update is done, so its delivery counter has nothing left to describe.
            await database.KeyDeleteAsync(DeliveryKey(entryId)).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.StreamAckFailed(exception);
            throw;
        }
    }

    private static async Task<bool> DelayAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(200, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }
}

internal static partial class RedisUpdateChannelLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Reading the update stream failed")]
    internal static partial void StreamReadFailed(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Acknowledging a stream entry failed")]
    internal static partial void StreamAckFailed(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 10, Level = LogLevel.Warning, Message = "Counting a delivery failed; the attempt cap falls back to the worker's own count")]
    internal static partial void DeliveryCountFailed(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Claiming stale pending entries failed")]
    internal static partial void StreamClaimFailed(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "Creating the consumer group failed")]
    internal static partial void StreamGroupFailed(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 5, Level = LogLevel.Warning, Message = "Discarding a malformed stream entry")]
    internal static partial void StreamPayloadInvalid(this ILogger logger);

    [LoggerMessage(EventId = 6, Level = LogLevel.Information, Message = "Reading a pre-1.8 stream payload; it will be rewritten in the current format on the next enqueue")]
    internal static partial void StreamLegacyPayload(this ILogger logger);
}
