using Cnet;
using Telegram.Bot.Exceptions;

namespace Cnet.Tests;

public sealed class RetryExecutorTests
{
    [Fact]
    public async Task AmbiguousTransportFailureIsNotRetriedWhenDisabled()
    {
        var attempts = 0;
        await Assert.ThrowsAsync<HttpRequestException>(() => RetryExecutor.ExecuteAsync<int>(
            _ => { attempts++; throw new HttpRequestException("unknown outcome"); }, 3, retryTransport: false));
        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task RetriesUntilSuccess()
    {
        var attempts = 0;

        var result = await RetryExecutor.ExecuteAsync(
            _ =>
            {
                attempts++;
                return attempts < 3
                    ? throw new HttpRequestException("transient")
                    : Task.FromResult(42);
            },
            maxAttempts: 3);

        Assert.Equal(42, result);
        Assert.Equal(3, attempts);
    }

    [Fact]
    public async Task GivesUpAfterMaxAttempts()
    {
        var attempts = 0;

        await Assert.ThrowsAsync<HttpRequestException>(() => RetryExecutor.ExecuteAsync(
            _ =>
            {
                attempts++;
                throw new HttpRequestException("always failing");
            },
            maxAttempts: 2));

        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task DoesNotRetryNonTransientFailures()
    {
        var attempts = 0;

        await Assert.ThrowsAsync<InvalidOperationException>(() => RetryExecutor.ExecuteAsync(
            _ =>
            {
                attempts++;
                throw new InvalidOperationException("bug");
            },
            maxAttempts: 3));

        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task RejectsNonPositiveMaxAttempts()
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            RetryExecutor.ExecuteAsync(_ => Task.CompletedTask, maxAttempts: 0));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            RetryExecutor.ExecuteAsync(_ => Task.FromResult(1), maxAttempts: 0));
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            RetryExecutor.ExecuteAsync((Func<CancellationToken, Task>)null!, maxAttempts: 1));
    }

    [Fact]
    public async Task ExponentialBackoffBetweenTransportFailures()
    {
        var attempts = 0;
        var started = Environment.TickCount64;

        await Assert.ThrowsAsync<RequestException>(() => RetryExecutor.ExecuteAsync<int>(
            _ =>
            {
                attempts++;
                throw new RequestException("transient");
            },
            maxAttempts: 2));

        var elapsed = Environment.TickCount64 - started;

        Assert.Equal(2, attempts);
        Assert.True(elapsed >= 200, $"expected backoff, took {elapsed}ms");
    }
}
