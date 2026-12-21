using BenchmarkDotNet.Attributes;
using Cnet.Pipeline;
using Cnet.Throttling;
using Microsoft.Extensions.Options;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;

namespace Cnet.Benchmarks;

[MemoryDiagnoser]
public class InfrastructureBenchmarks : IDisposable
{
    private BoundedUpdateChannel _channel = null!;
    private InMemoryReplayGuard _guard = null!;
    private OutboundThrottle _throttle = null!;
    private ChatGatePool _gates = null!;
    private Update _update = null!;
    private int _updateId;

    [GlobalSetup]
    public void Setup()
    {
        _channel = new BoundedUpdateChannel(Options.Create(new CnetOptions { UpdateQueueCapacity = 65536 }));
        _guard = new InMemoryReplayGuard();
        _throttle = new OutboundThrottle(Options.Create(new CnetOptions
        {
            EnableOutboundThrottle = true,
            OutboundGlobalPerSecond = int.MaxValue,
            OutboundPerChatIntervalMilliseconds = 0,
        }));
        _gates = new ChatGatePool();
        _update = new Update
        {
            Id = 1,
            Message = new Message
            {
                Id = 1,
                Date = DateTime.UtcNow,
                Chat = new Chat { Id = 1, Type = ChatType.Private },
                From = new User { Id = 1, FirstName = "Bench" },
            },
        };
    }

    public void Dispose()
    {
        _throttle.Dispose();
        GC.SuppressFinalize(this);
    }

    [Benchmark]
    public bool ReplayGuardRegister()
        => _guard.TryRegister(Interlocked.Increment(ref _updateId));

    [Benchmark]
    public async ValueTask EnqueueAndDequeue()
    {
        await _channel.EnqueueAsync(_update, CancellationToken.None);
        _ = await ((IUpdateSource)_channel).ReadAsync(CancellationToken.None);
    }

    [Benchmark]
    public async ValueTask EnqueueAndDequeueWithLease()
    {
        await _channel.EnqueueAsync(_update, CancellationToken.None);
        var lease = await _channel.DequeueAsync(CancellationToken.None);
        await lease!.CompleteAsync();
    }

    [Benchmark]
    public ValueTask ThrottleFastPath() => _throttle.WaitAsyncFast(1);

    [Benchmark]
    public async ValueTask ChatGateRoundTrip()
    {
        using var lease = await _gates.EnterAsync(1);
    }
}
