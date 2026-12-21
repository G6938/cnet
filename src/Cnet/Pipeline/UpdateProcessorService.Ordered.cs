using System.Threading.Channels;
using Telegram.Bot.Types;

namespace Cnet.Pipeline;

public sealed partial class UpdateProcessorService
{
    private readonly record struct Work(Update Update, UpdateLease? Lease, long? Chat);

    private async Task RunOrderedAsync(CancellationToken token)
    {
        var count = options.Value.WorkerConcurrency;
        using var capacity = new SemaphoreSlim(count + Math.Min(options.Value.UpdateQueueCapacity, 256));
        var ready = Channel.CreateUnbounded<Work>();
        var pending = new Dictionary<long, Queue<Work>?>();
        var sync = new Lock();
        var outstanding = 1;

        void Finish()
        {
            if (Interlocked.Decrement(ref outstanding) == 0)
            {
                ready.Writer.TryComplete();
            }
        }

        void Schedule(Work work)
        {
            Interlocked.Increment(ref outstanding);
            if (work.Chat is long chat)
            {
                lock (sync)
                {
                    if (!pending.TryAdd(chat, null))
                    {
                        (pending[chat] ??= new Queue<Work>()).Enqueue(work);
                        return;
                    }
                }
            }

            ready.Writer.TryWrite(work);
        }

        async Task ConsumeReadyAsync()
        {
            await foreach (var work in ready.Reader.ReadAllAsync(CancellationToken.None).ConfigureAwait(false))
            {
                try
                {
                    if (!token.IsCancellationRequested)
                    {
                        await ProcessWorkAsync(work.Update, work.Lease, token).ConfigureAwait(false);
                    }
                }
                catch (Exception exception)
                {
                    logger.UpdateProcessingFailed(exception, work.Update.Id);
                }
                finally
                {
                    if (work.Chat is long chat)
                    {
                        lock (sync)
                        {
                            if (pending[chat] is { } queue && queue.TryDequeue(out var next))
                            {
                                ready.Writer.TryWrite(next);
                            }
                            else
                            {
                                pending.Remove(chat);
                            }
                        }
                    }

                    capacity.Release();
                    Finish();
                }
            }
        }

        var workers = new Task[count];
        for (var i = 0; i < count; i++)
        {
            workers[i] = ConsumeReadyAsync();
        }

        try
        {
            while (!token.IsCancellationRequested)
            {
                await capacity.WaitAsync(token).ConfigureAwait(false);
                if (await ReadWorkAsync(token).ConfigureAwait(false) is not { } work)
                {
                    break;
                }

                Schedule(work);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        finally
        {
            Finish();
            await Task.WhenAll(workers).ConfigureAwait(false);
        }
    }
}
