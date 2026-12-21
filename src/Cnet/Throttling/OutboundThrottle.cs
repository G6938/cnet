using Microsoft.Extensions.Options;

namespace Cnet.Throttling;

public interface IOutboundThrottle
{
    Task WaitAsync(long chatId, CancellationToken cancellationToken = default);
}

public interface IFastOutboundThrottle
{
    ValueTask WaitAsyncFast(long chatId, CancellationToken cancellationToken = default);
}

public sealed class OutboundThrottle : IOutboundThrottle, IFastOutboundThrottle, IDisposable
{
    private const int MaxTrackedChats = 100_000;
    private const long WindowMilliseconds = 1000;
    private const int BucketCount = (int)WindowMilliseconds;

    private readonly IOptions<CnetOptions> _options;
    private readonly Lock _gate = new();
    private readonly int[] _globalBuckets = new int[BucketCount];
    private readonly long[] _globalBucketTicks = new long[BucketCount];
    private readonly Dictionary<long, LinkedListNode<ChatState>> _chats = [];
    private readonly LinkedList<ChatState> _chatOrder = new();
    private int _globalTotal;
    private long _lastGlobalTick = long.MinValue;

    public OutboundThrottle(IOptions<CnetOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var value = options.Value;
        ArgumentOutOfRangeException.ThrowIfNegative(value.OutboundPerChatIntervalMilliseconds);
        if (value.EnableOutboundThrottle)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value.OutboundGlobalPerSecond, 1);
        }

        _options = options;
    }

    public Task WaitAsync(long chatId, CancellationToken cancellationToken = default)
        => WaitAsyncFast(chatId, cancellationToken).AsTask();

    public ValueTask WaitAsyncFast(long chatId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var settings = _options.Value;
        if (!settings.EnableOutboundThrottle)
        {
            return ValueTask.CompletedTask;
        }

        int waitMilliseconds;
        lock (_gate)
        {
            if (TryReserve(chatId, settings, out waitMilliseconds))
            {
                return ValueTask.CompletedTask;
            }
        }

        return WaitAndRetryAsync(chatId, settings, waitMilliseconds, cancellationToken);
    }

    private async ValueTask WaitAndRetryAsync(
        long chatId,
        CnetOptions settings,
        int waitMilliseconds,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            await Task.Delay(waitMilliseconds, cancellationToken).ConfigureAwait(false);

            lock (_gate)
            {
                if (TryReserve(chatId, settings, out waitMilliseconds))
                {
                    return;
                }
            }
        }
    }

    private bool TryReserve(long chatId, CnetOptions settings, out int waitMilliseconds)
    {
        var now = Environment.TickCount64;
        AdvanceGlobal(now);

        var interval = settings.OutboundPerChatIntervalMilliseconds;
        var chatWait = 0L;
        LinkedListNode<ChatState>? node = null;

        if (interval > 0)
        {
            var staleThreshold = interval * 10L;
            while (_chatOrder.First is { } first && now - first.Value.LastSend > staleThreshold)
            {
                _chatOrder.RemoveFirst();
                _chats.Remove(first.Value.ChatId);
            }

            _chats.TryGetValue(chatId, out node);
            if (node is not null)
            {
                chatWait = interval - (now - node.Value.LastSend);
            }
        }

        var globalReady = _globalTotal < settings.OutboundGlobalPerSecond;

        if (chatWait <= 0 && globalReady)
        {
            AddGlobal(now);

            if (interval > 0)
            {
                if (node is null)
                {
                    node = _chatOrder.AddLast(new ChatState(chatId, now));
                    _chats[chatId] = node;
                }
                else
                {
                    node.Value = new ChatState(chatId, now);
                    _chatOrder.Remove(node);
                    _chatOrder.AddLast(node);
                }

                if (_chats.Count > MaxTrackedChats)
                {
                    var oldest = _chatOrder.First!;
                    _chatOrder.RemoveFirst();
                    _chats.Remove(oldest.Value.ChatId);
                }
            }

            waitMilliseconds = 0;
            return true;
        }

        var wait = Math.Max(chatWait, 10);
        if (!globalReady)
        {
            wait = Math.Max(wait, GlobalWait(now));
        }

        waitMilliseconds = (int)Math.Clamp(wait, 1, WindowMilliseconds);
        return false;
    }

    private void AdvanceGlobal(long now)
    {
        if (_lastGlobalTick == long.MinValue)
        {
            _lastGlobalTick = now;
            return;
        }

        var elapsed = now - _lastGlobalTick;
        if (elapsed <= 0)
        {
            return;
        }

        if (elapsed >= WindowMilliseconds)
        {
            Array.Clear(_globalBuckets);
            Array.Clear(_globalBucketTicks);
            _globalTotal = 0;
            _lastGlobalTick = now;
            return;
        }

        for (var tick = _lastGlobalTick + 1; tick <= now; tick++)
        {
            var slot = (int)(tick % BucketCount);
            var count = _globalBuckets[slot];
            if (count != 0)
            {
                _globalTotal -= count;
                _globalBuckets[slot] = 0;
                _globalBucketTicks[slot] = 0;
            }
        }

        _lastGlobalTick = now;
    }

    private void AddGlobal(long now)
    {
        var slot = (int)(now % BucketCount);
        _globalBuckets[slot]++;
        _globalBucketTicks[slot] = now;
        _globalTotal++;
    }

    private long GlobalWait(long now)
    {
        var oldest = long.MaxValue;
        for (var slot = 0; slot < BucketCount; slot++)
        {
            if (_globalBuckets[slot] > 0 && _globalBucketTicks[slot] < oldest)
            {
                oldest = _globalBucketTicks[slot];
            }
        }

        return oldest == long.MaxValue ? 1 : Math.Max(1, WindowMilliseconds - (now - oldest));
    }

    public void Dispose()
    {
    }

    private readonly record struct ChatState(long ChatId, long LastSend);
}
