using BenchmarkDotNet.Attributes;
using Cnet.DependencyInjection;
using Cnet.Pipeline;
using Cnet.Routing;
using Cnet.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;

namespace Cnet.Benchmarks;

[MemoryDiagnoser]
public class PipelineBenchmarks
{
    private LazyUpdateScopes _lazy = null!;
    private ServiceProvider _provider = null!;
    private Update _commandUpdate = null!;
    private Update _callbackUpdate = null!;
    private Update _pingUpdate = null!;

    [GlobalSetup(Targets = [nameof(CommandUpdate), nameof(CommandRouteOnly), nameof(CallbackUpdate), nameof(ScopeOnly), nameof(ScopeAndPipeline), nameof(LazyCommandUpdate), nameof(LazyCommandRouteOnly)])]
    public void Setup()
    {
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.None));
        services
            .AddCnet(options =>
            {
                options.BotToken = "123456:bench";
                options.EnableOutboundThrottle = false;
            })
            .UseLazyScopes()
            .UseChatIsolation()
            .UseReplayGuard()
            .OnCommand("start", static context => context.ReplyAsync("ok"))
            .OnCommand("ping", static _ => Task.CompletedTask)
            .OnCallback("menu", static context => context.AnswerAsync());

        services.RemoveAll<Telegram.Bot.ITelegramBotClient>();
        services.AddSingleton<Telegram.Bot.ITelegramBotClient>(new FakeBotClient());

        _provider = services.BuildServiceProvider();

        _lazy = _provider.GetRequiredService<LazyUpdateScopes>();
        _commandUpdate = new Update
        {
            Id = 1,
            Message = new Message
            {
                Id = 1,
                Date = DateTime.UtcNow,
                Chat = new Chat { Id = 1, Type = ChatType.Private },
                From = new User { Id = 1, FirstName = "Bench" },
                Text = "/start",
            },
        };

        var query = new CallbackQuery
        {
            Id = "1",
            From = new User { Id = 1, FirstName = "Bench" },
            Data = "menu:home",
            ChatInstance = "ci",
            Message = new Message { Id = 1, Date = DateTime.UtcNow, Chat = new Chat { Id = 1, Type = ChatType.Private } },
        };

        _callbackUpdate = new Update { Id = 2, CallbackQuery = query };
        _pingUpdate = new Update
        {
            Id = 3,
            Message = new Message
            {
                Id = 2,
                Date = DateTime.UtcNow,
                Chat = new Chat { Id = 1, Type = ChatType.Private },
                From = new User { Id = 1, FirstName = "Bench" },
                Text = "/ping",
            },
        };

        Dispatch(_commandUpdate).GetAwaiter().GetResult();
        Dispatch(_pingUpdate).GetAwaiter().GetResult();
        Dispatch(_callbackUpdate).GetAwaiter().GetResult();
        _updateId = 3;
    }

    private int _updateId = 3;

    private Update[] _inputs = null!;
    private int _index;

    [GlobalSetup(Targets = [nameof(PreparedCommandUpdate), nameof(LazyPreparedCommandUpdate)])]
    public void PrepareInputs()
    {
        Setup();
        _inputs = Enumerable.Range(0, 131072).Select(_ => Next(_commandUpdate)).ToArray();
    }

    [Benchmark]
    public Task PreparedCommandUpdate() => Dispatch(_inputs[_index++ & (_inputs.Length - 1)]);

    [Benchmark]
    public Task LazyPreparedCommandUpdate() => DispatchLazy(_inputs[_index++ & (_inputs.Length - 1)]);

    [Benchmark]
    public Task LazyCommandUpdate() => DispatchLazy(Next(_commandUpdate));

    [Benchmark]
    public Task LazyCommandRouteOnly() => DispatchLazy(Next(_pingUpdate));

    private async Task DispatchLazy(Update update)
    {
        await using var deferred = _lazy.Open();
        var context = _lazy.Pipeline.CreateContext(update, _lazy.Client, deferred, CancellationToken.None);
        await _lazy.Pipeline.ExecuteAsync(context).ConfigureAwait(false);
    }

    [Benchmark(Baseline = true)]
    public Task CommandUpdate() => Dispatch(Next(_commandUpdate));

    [Benchmark]
    public Task CommandRouteOnly() => Dispatch(Next(_pingUpdate));

    [Benchmark]
    public Task CallbackUpdate() => Dispatch(Next(_callbackUpdate));

    [Benchmark]
    public async Task ScopeOnly()
    {
        await using var scope = _provider.CreateAsyncScope();
        _ = scope.ServiceProvider.GetRequiredService<CnetClient>();
    }

    [Benchmark]
    public async Task ScopeAndPipeline()
    {
        await using var scope = _provider.CreateAsyncScope();
        _ = scope.ServiceProvider.GetRequiredService<CnetClient>();
        _ = scope.ServiceProvider.GetRequiredService<UpdatePipeline>();
    }

    [GlobalCleanup]
    public void Cleanup() => _provider.Dispose();

    private Update Next(Update template)
    {
        var id = Interlocked.Increment(ref _updateId);
        return template.Message is { } message
            ? new Update { Id = id, Message = message }
            : new Update { Id = id, CallbackQuery = template.CallbackQuery };
    }

    private async Task Dispatch(Update update)
    {
        await using var scope = _provider.CreateAsyncScope();
        var client = scope.ServiceProvider.GetRequiredService<CnetClient>();
        var pipeline = scope.ServiceProvider.GetRequiredService<UpdatePipeline>();
        var context = pipeline.CreateContext(update, client, scope.ServiceProvider, CancellationToken.None);
        await pipeline.ExecuteAsync(context).ConfigureAwait(false);
    }
}
