using Telegram.Bot.Exceptions;

namespace Cnet;

public static class RetryExecutor
{
    private const int BaseBackoffMilliseconds = 250;
    private const int MaxBackoffMilliseconds = 30_000;
    private const int MaxRetryAfterSeconds = 86_400;

    public static Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> action, int maxAttempts, CancellationToken cancellationToken)
        => ExecuteAsync(action, maxAttempts, true, cancellationToken);

    public static Task ExecuteAsync(Func<CancellationToken, Task> action, int maxAttempts, CancellationToken cancellationToken)
        => ExecuteAsync(action, maxAttempts, true, cancellationToken);

    public static async Task<T> ExecuteAsync<T>(
        Func<CancellationToken, Task<T>> action,
        int maxAttempts,
        bool retryTransport = true, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxAttempts, 1);

        return await ExecuteStateAsync(action, static (send, ct) => send(ct), maxAttempts, retryTransport, cancellationToken).ConfigureAwait(false);
    }

    internal static async ValueTask<T> ExecuteStateAsync<TState, T>(
        TState state,
        Func<TState, CancellationToken, Task<T>> action,
        int maxAttempts,
        bool retryTransport, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await action(state, cancellationToken).ConfigureAwait(false);
            }
            catch (ApiRequestException exception) when (
                attempt < maxAttempts && exception.Parameters?.RetryAfter is int retryAfter)
            {
                await Task.Delay(RetryAfterDelay(retryAfter), cancellationToken).ConfigureAwait(false);
            }
            catch (RequestException exception) when (
                retryTransport && attempt < maxAttempts && exception is not ApiRequestException)
            {
                await Task.Delay(BackoffDelay(attempt), cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException) when (retryTransport && attempt < maxAttempts)
            {
                await Task.Delay(BackoffDelay(attempt), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public static async Task ExecuteAsync(
        Func<CancellationToken, Task> action,
        int maxAttempts,
        bool retryTransport = true, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxAttempts, 1);

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await action(cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (ApiRequestException exception) when (
                attempt < maxAttempts && exception.Parameters?.RetryAfter is int retryAfter)
            {
                await Task.Delay(RetryAfterDelay(retryAfter), cancellationToken).ConfigureAwait(false);
            }
            catch (RequestException exception) when (
                retryTransport && attempt < maxAttempts && exception is not ApiRequestException)
            {
                await Task.Delay(BackoffDelay(attempt), cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException) when (retryTransport && attempt < maxAttempts)
            {
                await Task.Delay(BackoffDelay(attempt), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    internal static TimeSpan RetryAfterDelay(int retryAfterSeconds)
        => TimeSpan.FromSeconds(Math.Clamp(retryAfterSeconds, 0, MaxRetryAfterSeconds));

    private static TimeSpan BackoffDelay(int attempt)
        => TimeSpan.FromMilliseconds(Math.Min((long)BaseBackoffMilliseconds * attempt, MaxBackoffMilliseconds));
}
