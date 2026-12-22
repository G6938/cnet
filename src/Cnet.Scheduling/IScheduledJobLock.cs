namespace Cnet.Scheduling;

/// <summary>
/// The seam for running one schedule across several instances. The default implementation holds the
/// lock inside the process, which is correct for a single instance; a Redis or database implementation
/// makes the same job run on exactly one replica per slot.
/// </summary>
public interface IScheduledJobLock
{
    /// <summary>
    /// Takes the slot for <paramref name="job"/>. Returns <c>null</c> when another instance already
    /// owns it, and something that releases it when it ends. Disposing is required.
    /// </summary>
    Task<IAsyncDisposable?> TryAcquireAsync(string job, DateTimeOffset due, CancellationToken cancellationToken);
}

/// <summary>
/// The single-process lock: every slot is owned by whoever asks first, which is always this process.
/// Register another <see cref="IScheduledJobLock"/> to coordinate replicas.
/// </summary>
public sealed class InProcessJobLock : IScheduledJobLock
{
    /// <summary>Always granted; there is nothing to contend against inside one process.</summary>
    public Task<IAsyncDisposable?> TryAcquireAsync(string job, DateTimeOffset due, CancellationToken cancellationToken)
        => Task.FromResult<IAsyncDisposable?>(NoopRelease.Instance);

    private sealed class NoopRelease : IAsyncDisposable
    {
        public static readonly NoopRelease Instance = new();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
