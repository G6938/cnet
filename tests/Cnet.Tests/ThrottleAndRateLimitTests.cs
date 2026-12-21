using System.Collections.Concurrent;
using System.Reflection;
using Cnet.Pipeline;
using Cnet.Throttling;
using Microsoft.Extensions.Options;

namespace Cnet.Tests;

public sealed class ThrottleAndRateLimitTests
{
    [Fact]
    public void OutboundThrottleValidatesOptions()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new OutboundThrottle(Options.Create(new CnetOptions
        {
            EnableOutboundThrottle = false,
            OutboundPerChatIntervalMilliseconds = -1,
        })));

        Assert.Throws<ArgumentOutOfRangeException>(() => new OutboundThrottle(Options.Create(new CnetOptions
        {
            EnableOutboundThrottle = true,
            OutboundGlobalPerSecond = 0,
        })));

        using var disabled = new OutboundThrottle(Options.Create(new CnetOptions
        {
            EnableOutboundThrottle = false,
            OutboundGlobalPerSecond = 0,
        }));
    }

    [Fact]
    public async Task OutboundThrottleCancelsWhileWaiting()
    {
        using var throttle = new OutboundThrottle(Options.Create(new CnetOptions
        {
            OutboundPerChatIntervalMilliseconds = 5000,
            OutboundGlobalPerSecond = 100,
        }));

        await throttle.WaitAsync(1);

        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => throttle.WaitAsync(1, canceled.Token));

        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        var started = Environment.TickCount64;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => throttle.WaitAsync(1, cancellation.Token));
        Assert.True(Environment.TickCount64 - started < 1000);
    }

    [Fact]
    public async Task OutboundThrottleEnforcesGlobalWindow()
    {
        using var throttle = new OutboundThrottle(Options.Create(new CnetOptions
        {
            OutboundPerChatIntervalMilliseconds = 0,
            OutboundGlobalPerSecond = 2,
        }));

        await throttle.WaitAsync(1);
        await throttle.WaitAsync(2);

        using var blocked = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => throttle.WaitAsync(3, blocked.Token));

        await Task.Delay(1050);
        await throttle.WaitAsync(3);
    }

    [Fact]
    public async Task InboundRateLimitCancellationTokenIsHonored()
    {
        var limiter = new InboundRateLimitState(2);
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await limiter.TryRegisterAsync(1, canceled.Token));
    }

    [Fact]
    public void InboundRateLimitFailsClosedAtCapacity()
    {
        var limiter = new InboundRateLimitState(5, static () => 42);

        for (var user = 0; user < 100_000; user++)
        {
            Assert.True(limiter.TryRegister(user));
        }

        Assert.False(limiter.TryRegister(100_000));
        Assert.True(limiter.TryRegister(0));
    }

    [Fact]
    public void InboundRateLimitRemovesExpiredEntriesToFreeCapacity()
    {
        var limiter = new InboundRateLimitState(5, static () => 42);
        for (var user = 0; user < 100_000; user++)
        {
            Assert.True(limiter.TryRegister(user));
        }

        var field = typeof(InboundRateLimitState).GetField("_counters", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var counters = (ConcurrentDictionary<long, (long WindowIndex, int Count)>)field.GetValue(limiter)!;
        foreach (var pair in counters)
        {
            counters[pair.Key] = (pair.Value.WindowIndex - 1, pair.Value.Count);
        }

        Assert.True(limiter.TryRegister(100_000));
        Assert.Single(counters);
        Assert.True(counters.ContainsKey(100_000));
    }
}
