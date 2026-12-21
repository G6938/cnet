using System.Runtime.CompilerServices;
using Cnet.Routing;
using Microsoft.Extensions.DependencyInjection;
using Telegram.Bot.Types;

namespace Cnet.Pipeline;

public delegate Task UpdateStep(UpdateContext context);

public interface IUpdateMiddleware
{
    Task InvokeAsync(UpdateContext context, UpdateStep nextStep);
}

public interface IReplayGuard
{
    ValueTask<bool> TryRegisterAsync(int updateId, CancellationToken cancellationToken = default);
}

public sealed class UpdatePipeline
{
    private static readonly ConditionalWeakTable<CnetRouter, PipelineCache> Caches = new();
    private readonly UpdateStep _entryPoint;
    private readonly CnetRouter? _commandRouter;

    internal static UpdatePipeline Resolve(IServiceProvider services)
    {
        var router = services.GetRequiredService<CnetRouter>();
        var middleware = services.GetServices<IUpdateMiddleware>();
        return Caches.GetValue(router, static key => new PipelineCache(key)).Get(middleware);
    }

    private sealed class PipelineCache(CnetRouter router)
    {
        private readonly ConditionalWeakTable<IEnumerable<IUpdateMiddleware>, UpdatePipeline> _pipelines = new();
        private readonly ConditionalWeakTable<IEnumerable<IUpdateMiddleware>, UpdatePipeline>.CreateValueCallback _create =
            middleware => new UpdatePipeline(middleware, router);

        public UpdatePipeline Get(IEnumerable<IUpdateMiddleware> middleware) => _pipelines.GetValue(middleware, _create);
    }

    public UpdatePipeline(IEnumerable<IUpdateMiddleware> middlewares, CnetRouter router)
    {
        ArgumentNullException.ThrowIfNull(middlewares);
        ArgumentNullException.ThrowIfNull(router);

        var chain = middlewares as IUpdateMiddleware[] ?? [.. middlewares];
        if (Array.TrueForAll(chain, static item => item is ChatIsolationMiddleware or ReplayGuardMiddleware or InboundRateLimitMiddleware))
        {
            _commandRouter = router;
        }

        UpdateStep step = context => context is CommandContext { PreparedHandler: { } handler } command
            ? handler(command)
            : router.RouteAsync(context);
        for (var index = chain.Length - 1; index >= 0; index--)
        {
            var middleware = chain[index];
            var next = step;
            step = context => middleware.InvokeAsync(context, next);
        }

        _entryPoint = step;
    }

    public UpdateContext CreateContext(Update update, CnetClient client, IServiceProvider services, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(update);
        return _commandRouter?.PrepareCommand(update, client, services, token)
            ?? new UpdateContext(update, client, services, token);
    }

    public Task ExecuteAsync(UpdateContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return _entryPoint(context);
    }
}

public interface IReversibleReplayGuard : IReplayGuard
{
    void Release(int updateId);
}

public sealed class InMemoryReplayGuard : IReversibleReplayGuard
{
    private const int ShardCount = 16;
    private const int MaxTrackedPerShard = 100_000 / ShardCount;

    private readonly Shard[] _shards = CreateShards();

    public ValueTask<bool> TryRegisterAsync(int updateId, CancellationToken cancellationToken = default)
        => ValueTask.FromResult(TryRegister(updateId));

    public bool TryRegister(int updateId)
        => _shards[(int)((uint)updateId % ShardCount)].TryRegister(updateId);

    public void Release(int updateId)
        => _shards[(int)((uint)updateId % ShardCount)].Release(updateId);

    private static Shard[] CreateShards()
    {
        var shards = new Shard[ShardCount];
        for (var i = 0; i < shards.Length; i++)
        {
            shards[i] = new Shard();
        }

        return shards;
    }

    private sealed class Shard
    {
        private readonly Dictionary<int, LinkedListNode<int>> _seen = [];
        private readonly LinkedList<int> _order = new();
        private readonly Lock _gate = new();

        public void Release(int updateId)
        {
            lock (_gate)
            {
                if (_seen.Remove(updateId, out var node))
                {
                    _order.Remove(node);
                }
            }
        }

        public bool TryRegister(int updateId)
        {
            lock (_gate)
            {
                if (_seen.ContainsKey(updateId))
                {
                    return false;
                }

                _seen.Add(updateId, _order.AddLast(updateId));
                if (_order.Count > MaxTrackedPerShard)
                {
                    var oldest = _order.First!;
                    _seen.Remove(oldest.Value);
                    _order.RemoveFirst();
                }

                return true;
            }
        }
    }
}

public sealed class ReplayGuardMiddleware(IReplayGuard guard) : IUpdateMiddleware
{
    public async Task InvokeAsync(UpdateContext context, UpdateStep nextStep)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(nextStep);

        if (context.RetryOnFailure && guard is not IReversibleReplayGuard)
        {
            throw new InvalidOperationException("RetryFailedLeasedUpdates requires a reversible replay guard.");
        }

        if (await guard.TryRegisterAsync(context.Update.Id, context.CancellationToken).ConfigureAwait(false))
        {
            try
            {
                await nextStep(context).ConfigureAwait(false);
            }
            catch
            {
                if (context.RetryOnFailure)
                {
                    ((IReversibleReplayGuard)guard).Release(context.Update.Id);
                }

                throw;
            }
        }
    }
}
