using System.Threading.Channels;
using Microsoft.Extensions.Options;
using Telegram.Bot.Types;

namespace Cnet.Pipeline;

public sealed class UpdateLease
{
    private readonly Func<CancellationToken, ValueTask> _onComplete;

    /// <summary>Kept for callers built against 1.8, where an update had no attempt count yet.</summary>
    public UpdateLease(Update update, Func<CancellationToken, ValueTask> onComplete)
        : this(update, onComplete, 0)
    {
    }

    public UpdateLease(Update update, Func<CancellationToken, ValueTask> onComplete, int attempts)
    {
        ArgumentNullException.ThrowIfNull(update);
        ArgumentNullException.ThrowIfNull(onComplete);

        Update = update;
        Attempts = attempts;
        _onComplete = onComplete;
    }

    public Update Update { get; }

    /// <summary>
    /// How many times the queue has handed this update out, counted by the channel so the number
    /// survives a restart and is shared between replicas. <c>0</c> means the channel does not track
    /// it and the processor counts in memory instead.
    /// </summary>
    public int Attempts { get; }

    public ValueTask CompleteAsync(CancellationToken cancellationToken = default) => _onComplete(cancellationToken);
}

public interface IUpdateChannel
{
    ValueTask EnqueueAsync(Update update, CancellationToken cancellationToken);

    ValueTask<UpdateLease?> DequeueAsync(CancellationToken cancellationToken);

    void Complete();

    /// <summary>
    /// True when this channel fills <see cref="UpdateLease.Attempts"/> itself, so the attempt cap holds
    /// across restarts and replicas. A channel that returns <c>false</c> still has a cap — the
    /// processor counts in its own memory — but that count is per process.
    /// </summary>
    bool ReportsAttempts => false;
}

public interface IUpdateSource
{
    ValueTask<Update?> ReadAsync(CancellationToken cancellationToken);
}

public sealed class BoundedUpdateChannel : IUpdateChannel, IUpdateSource
{
    private readonly Channel<Update> _channel;

    public BoundedUpdateChannel(IOptions<CnetOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);

        _channel = Channel.CreateBounded<Update>(new BoundedChannelOptions(options.Value.UpdateQueueCapacity)
        {
            SingleReader = false,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait,
        });
    }

    public ValueTask EnqueueAsync(Update update, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);
        return _channel.Writer.WriteAsync(update, cancellationToken);
    }

    public async ValueTask<UpdateLease?> DequeueAsync(CancellationToken cancellationToken)
    {
        var update = await ReadAsync(cancellationToken).ConfigureAwait(false);
        return update is null ? null : new UpdateLease(update, static _ => ValueTask.CompletedTask);
    }

    public async ValueTask<Update?> ReadAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await _channel.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (ChannelClosedException)
        {
            return null;
        }
    }

    public void Complete() => _channel.Writer.TryComplete();
}
