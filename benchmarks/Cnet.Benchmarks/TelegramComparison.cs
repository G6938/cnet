using BenchmarkDotNet.Attributes;
using Cnet.DependencyInjection;
using Cnet.Pipeline;
using Cnet.Testing;
using Microsoft.Extensions.DependencyInjection;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;

namespace Cnet.Benchmarks;

[MemoryDiagnoser]
public class TelegramComparison
{
    private readonly FakeBotClient _bot = new() { RecordRequests = false };
    private readonly Update _input = new()
    {
        Id = 1,
        Message = new Message
        {
            Id = 7, Text = "/start", Chat = new Chat { Id = 42 },
            From = new User { Id = 42, FirstName = "Bench" },
        },
    };

    private LazyUpdateScopes _lazy = null!;
    private ServiceProvider _services = null!;

    [GlobalSetup]
    public void Setup()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddCnet(o =>
        {
            o.BotToken = "123456:bench";
            o.EnableOutboundThrottle = false;
            o.MaxSendAttempts = 1;
        }).UseLazyScopes().OnCommand("start", static ctx => ctx.ReplyAsync("ok"));
        services.AddSingleton<ITelegramBotClient>(_bot);
        _services = services.BuildServiceProvider();
        _lazy = _services.GetRequiredService<LazyUpdateScopes>();
    }

    [Benchmark(Baseline = true)]
    public async Task TelegramBot()
    {
        if (_input.Message is { From: not null } message
            && string.Equals(message.Text, "/start", StringComparison.OrdinalIgnoreCase))
        {
            await _bot.SendMessage(message.Chat.Id, "ok", parseMode: ParseMode.Html,
                linkPreviewOptions: LinkPreviewOptions.Disabled).ConfigureAwait(false);
        }
    }

    [Benchmark]
    public async Task Cnet()
    {
        await using var scope = _services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var pipeline = services.GetRequiredService<UpdatePipeline>();
        var context = pipeline.CreateContext(_input, services.GetRequiredService<CnetClient>(), services, CancellationToken.None);
        await pipeline.ExecuteAsync(context).ConfigureAwait(false);
    }

    [Benchmark]
    public async Task CnetLazy()
    {
        await using var deferred = _lazy.Open();
        var context = _lazy.Pipeline.CreateContext(_input, _lazy.Client, deferred, CancellationToken.None);
        await _lazy.Pipeline.ExecuteAsync(context).ConfigureAwait(false);
    }

    [GlobalCleanup]
    public void Cleanup() => _services.Dispose();
}
