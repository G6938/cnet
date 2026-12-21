using System.Threading.Channels;
using Microsoft.Extensions.Options;
using Telegram.Bot.Types;

namespace Cnet.Pipeline;

public sealed class UpdateLease
{
    private readonly Func<CancellationToken, ValueTask> _onComplete;

    public UpdateLease(Update update, Func<CancellationToken, ValueTask> onComplete)
    {
        ArgumentNullException.ThrowIfNull(update);
        ArgumentNullException.ThrowIfNull(onComplete);

        Update = update;
        _onComplete = onComplete;
    }

    public Update Update { get; }

    public ValueTask CompleteAsync(CancellationToken cancellationToken = default) => _onComplete(cancellationToken);
}

public interface IUpdateChannel
{
    ValueTask EnqueueAsync(Update update, CancellationToken cancellationToken);

    ValueTask<UpdateLease?> DequeueAsync(CancellationToken cancellationToken);

    void Complete();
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
