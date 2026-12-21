using System.Collections.Concurrent;
using Cnet.Routing;

namespace Cnet.Pipeline;

public interface IInboundRateLimiter
{
    ValueTask<bool> TryRegisterAsync(long userId, CancellationToken cancellationToken = default);
}

public sealed class InboundRateLimitState : IInboundRateLimiter
{
    private const int CleanupThreshold = 10_000;
    private const int MaxTrackedUsers = 100_000;
    private readonly ConcurrentDictionary<long, (long WindowIndex, int Count)> _counters = new();
    private readonly Func<long> _windowIndex;
    private int _operations;
    private int _cleaning;

    public InboundRateLimitState(int updatesPerMinutePerUser)
        : this(updatesPerMinutePerUser, static () => Environment.TickCount64 / 60000)
    {
    }

    internal InboundRateLimitState(int updatesPerMinutePerUser, Func<long> windowIndex)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(updatesPerMinutePerUser, 1);
        ArgumentNullException.ThrowIfNull(windowIndex);

        Limit = updatesPerMinutePerUser;
        _windowIndex = windowIndex;
    }

    public int Limit { get; }

    public ValueTask<bool> TryRegisterAsync(long userId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(TryRegister(userId));
    }

    public bool TryRegister(long userId)
    {
        var windowIndex = _windowIndex();

        while (true)
        {
            if (!_counters.TryGetValue(userId, out var current))
            {
                if (_counters.Count >= MaxTrackedUsers && !TryCleanupForCapacity(windowIndex))
                {
                    return false;
                }

                if (_counters.TryAdd(userId, (windowIndex, 1)))
                {
                    CleanupIfNeeded(windowIndex);
                    return true;
                }

                continue;
            }

            var allowed = current.WindowIndex != windowIndex || current.Count < Limit;
            var next = current.WindowIndex == windowIndex
                ? (windowIndex, allowed ? current.Count + 1 : current.Count)
                : (windowIndex, 1);

            if (_counters.TryUpdate(userId, next, current))
            {
                CleanupIfNeeded(windowIndex);
                return allowed;
            }
        }
    }

    private bool TryCleanupForCapacity(long windowIndex)
    {
        if (Interlocked.CompareExchange(ref _cleaning, 1, 0) != 0)
        {
            return false;
        }

        try
        {
            RemoveExpired(windowIndex);
        }
        finally
        {
            Volatile.Write(ref _cleaning, 0);
        }

        return _counters.Count < MaxTrackedUsers;
    }

    private void CleanupIfNeeded(long windowIndex)
    {
        if (_counters.Count <= CleanupThreshold || (Interlocked.Increment(ref _operations) & 1023) != 0)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _cleaning, 1, 0) != 0)
        {
            return;
        }

        try
        {
            RemoveExpired(windowIndex);
        }
        finally
        {
            Volatile.Write(ref _cleaning, 0);
        }
    }

    private void RemoveExpired(long windowIndex)
    {
        foreach (var pair in _counters)
        {
            if (pair.Value.WindowIndex != windowIndex)
            {
                ((ICollection<KeyValuePair<long, (long WindowIndex, int Count)>>)_counters).Remove(pair);
            }
        }
    }
}

public sealed class InboundRateLimitMiddleware(IInboundRateLimiter limiter) : IUpdateMiddleware
{
    public async Task InvokeAsync(UpdateContext context, UpdateStep nextStep)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(nextStep);

        if (context.FromId is long userId
            && !await limiter.TryRegisterAsync(userId, context.CancellationToken).ConfigureAwait(false))
        {
            return;
        }

        await nextStep(context).ConfigureAwait(false);
    }
}
