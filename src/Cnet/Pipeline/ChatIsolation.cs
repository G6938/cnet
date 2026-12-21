using Cnet.Routing;

namespace Cnet.Pipeline;

public sealed class ChatGatePool
{
    private readonly Lock _sync = new();
    private readonly Dictionary<long, Gate> _gates = [];
    private readonly Stack<Gate> _idle = new();

    public int TrackedChats
    {
        get
        {
            lock (_sync)
            {
                return _gates.Count;
            }
        }
    }

    public async ValueTask<ChatLease> EnterAsync(long chatId, CancellationToken cancellationToken = default)
    {
        Gate gate;
        Task wait;
        lock (_sync)
        {
            if (!_gates.TryGetValue(chatId, out gate!))
            {
                gate = _idle.TryPop(out var spare) ? spare : new Gate();
                _gates.Add(chatId, gate);
            }

            gate.Waiters++;
            wait = gate.Semaphore.WaitAsync(cancellationToken);
        }

        try
        {
            await wait.ConfigureAwait(false);
            return new ChatLease(this, chatId, gate);
        }
        catch
        {
            Exit(chatId, gate, entered: false);
            throw;
        }
    }

    internal void Exit(long chatId, Gate gate, bool entered)
    {
        lock (_sync)
        {
            if (entered)
            {
                gate.Semaphore.Release();
            }

            if (--gate.Waiters == 0)
            {
                _gates.Remove(chatId);
                if (_idle.Count < 64)
                {
                    _idle.Push(gate);
                }
            }
        }
    }
}

internal sealed class Gate
{
    public SemaphoreSlim Semaphore { get; } = new(1, 1);

    public int Waiters { get; set; }
}

public readonly struct ChatLease : IDisposable
{
    private readonly ChatGatePool? _pool;
    private readonly long _chatId;
    private readonly Gate? _gate;

    internal ChatLease(ChatGatePool pool, long chatId, Gate gate)
    {
        _pool = pool;
        _chatId = chatId;
        _gate = gate;
    }

    public void Dispose() => _pool?.Exit(_chatId, _gate!, entered: true);
}

public sealed class ChatIsolationMiddleware(ChatGatePool pool) : IUpdateMiddleware
{
    public async Task InvokeAsync(UpdateContext context, UpdateStep nextStep)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(nextStep);

        if (context.EffectiveChatId is not long chatId)
        {
            await nextStep(context).ConfigureAwait(false);
            return;
        }

        using var lease = await pool.EnterAsync(chatId, context.CancellationToken).ConfigureAwait(false);
        await nextStep(context).ConfigureAwait(false);
    }
}
