using BenchmarkDotNet.Attributes;
using Cnet.Routing;
using Cnet.Testing;
using Microsoft.Extensions.DependencyInjection;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;

namespace Cnet.Benchmarks;

[MemoryDiagnoser]
public class RoutingBenchmarks
{
    private static readonly Func<string, string, Task> LegacyHandler = static (_, _) => Task.CompletedTask;
    private static readonly Func<CommandContext, Task> Handler = static _ => Task.CompletedTask;

    [Params(10, 100, 1000)]
    public int Routes { get; set; }

    private Dictionary<string, Func<string, string, Task>> _legacyCommands = null!;
    private List<(string Prefix, Func<string, Task> Handler)> _legacyCallbacks = null!;
    private CnetRouter _router = null!;
    private UpdateContext _commandContext = null!;
    private UpdateContext _callbackContext = null!;
    private string _commandText = null!;
    private string _callbackData = null!;
    private CallbackQuery _callbackQuery = null!;

    [GlobalSetup]
    public void Setup()
    {
        var services = new ServiceCollection().BuildServiceProvider();
        var client = new CnetClient(new FakeBotClient(), new NoopThrottle(), Microsoft.Extensions.Options.Options.Create(new CnetOptions()));

        _legacyCommands = [];
        _legacyCallbacks = [];
        _router = new CnetRouter();

        for (var i = 0; i < Routes; i++)
        {
            var command = "command" + i;
            var prefix = "menu:" + i;
            _legacyCommands[command] = LegacyHandler;
            _router.AddCommand(command, Handler);
            _legacyCallbacks.Add((prefix, static _ => Task.CompletedTask));
            _router.AddCallback(prefix, static _ => Task.CompletedTask);
        }

        _legacyCallbacks.Sort((left, right) => right.Prefix.Length.CompareTo(left.Prefix.Length));

        var target = "command" + (Routes - 1);
        _commandText = "/" + target + "@bench_bot payload";
        var message = new Message
        {
            Id = 1,
            Date = DateTime.UtcNow,
            Chat = new Chat { Id = 1, Type = ChatType.Private },
            From = new User { Id = 1, FirstName = "Bench" },
            Text = _commandText,
        };

        _callbackData = "menu:" + (Routes - 1) + ":audio";
        _callbackQuery = new CallbackQuery
        {
            Id = "1",
            From = new User { Id = 1, FirstName = "Bench" },
            Data = _callbackData,
            ChatInstance = "ci",
            Message = new Message { Id = 1, Date = DateTime.UtcNow, Chat = new Chat { Id = 1, Type = ChatType.Private } },
        };

        _commandContext = new UpdateContext(new Update { Id = 1, Message = message }, client, services, CancellationToken.None);
        _callbackContext = new UpdateContext(new Update { Id = 2, CallbackQuery = _callbackQuery }, client, services, CancellationToken.None);

        _router.RouteAsync(_commandContext).GetAwaiter().GetResult();
        _router.RouteAsync(_callbackContext).GetAwaiter().GetResult();
    }

    [Benchmark(Baseline = true)]
    public bool LegacyCommandDispatch()
        => LegacyV17.TryMatch(_legacyCommands, _commandText, out _, out _, out _);

    [Benchmark]
    public Task CommandDispatch() => _router.RouteAsync(_commandContext);

    [Benchmark]
    public bool LegacyCallbackDispatch()
        => LegacyV17.TryMatchCallback(_legacyCallbacks, _callbackData, out _, out _);

    [Benchmark]
    public Task CallbackDispatch() => _router.RouteAsync(_callbackContext);

    private sealed class NoopThrottle : Cnet.Throttling.IOutboundThrottle
    {
        public Task WaitAsync(long chatId, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
