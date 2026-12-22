using System.Diagnostics;
using System.Globalization;
using Cnet.DependencyInjection;
using Cnet.Pipeline;
using Cnet.TelegramBot;
using Cnet.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Telegram.Bot;
using Telegram.Bot.Types;

namespace Cnet.Benchmarks;

internal static class LoadTest
{
    internal static async Task RunAsync(string[] args)
    {
        var count = args.Length > 1 ? int.Parse(args[1], CultureInfo.InvariantCulture) : 500_000;
        var workers = args.Length > 2 ? int.Parse(args[2], CultureInfo.InvariantCulture) : 8;
        var chats = args.Length > 3 ? int.Parse(args[3], CultureInfo.InvariantCulture) : 256;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(chats);
        var times = new long[count];
        var expected = new int[chats];
        var completed = 0;
        var failures = 0;
        var http = args.Length > 4 && args[4] == "--http";
        if (args.Contains("--raw", StringComparer.Ordinal))
        {
            await RawFloor.RunAsync(count, workers).ConfigureAwait(false);
            return;
        }

        var engine = args.Contains("--engine", StringComparer.Ordinal);
        await using var api = http ? await StartLocalApiAsync().ConfigureAwait(false) : null;
        var services = new ServiceCollection();
        services.AddLogging();
        var cnet = services.AddCnet(o =>
        {
            o.BotToken = "123456:bench";
            o.ApiBaseUrl = api?.Urls.Single();
            o.WorkerConcurrency = workers;
            o.UpdateQueueCapacity = 1024;
            o.EnableOutboundThrottle = false;
        }).UseLazyScopes().UseChatIsolation().UseReplayGuard().OnCommand("ping", async ctx =>
        {
            var id = ctx.Update.Id - 1;
            var chat = (int)ctx.ChatId - 1;
            if (Interlocked.Increment(ref expected[chat]) != id / chats + 1)
            {
                Interlocked.Increment(ref failures);
            }

            await ctx.ReplyAsync("ok").ConfigureAwait(false);
            times[id] = Stopwatch.GetTimestamp() - times[id];
            Interlocked.Increment(ref completed);
        });
        if (engine)
        {
            // Cnet.TelegramBot is not a package dependency of the benchmarks; the engine is reached
            // through the same seam the runtime uses.
            var fast = args.Contains("--fast", StringComparer.Ordinal);
            cnet.UseCnetTransport(
                fast ? Cnet.TelegramBot.AdapterModelFidelity.Fast : Cnet.TelegramBot.AdapterModelFidelity.Full,
                http ? null : new HttpClient(new NullHandler()));
        }
        else if (!http)
        {
            services.AddSingleton<ITelegramBotClient>(new FakeBotClient { RecordRequests = false });
        }

        await using var provider = services.BuildServiceProvider(validateScopes: true);
        var processor = provider.GetServices<IHostedService>().OfType<UpdateProcessorService>().Single();
        var queue = provider.GetRequiredService<IUpdateChannel>();
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        using var process = Process.GetCurrentProcess();
        await processor.StartAsync(limit.Token).ConfigureAwait(false);
        var startRam = process.WorkingSet64;
        var peak = startRam;
        var started = Stopwatch.GetTimestamp();
        for (var i = 0; i < count; i++)
        {
            var chat = i % chats + 1;
            var update = new Update { Id = i + 1, Message = new Message
            {
                Text = "/ping", Id = i + 1, Chat = new Chat { Id = chat },
                From = new User { Id = chat, FirstName = "Load" },
            } };
            times[i] = Stopwatch.GetTimestamp();
            await queue.EnqueueAsync(update, limit.Token).ConfigureAwait(false);
            if ((i & 4095) == 0)
            {
                process.Refresh();
                peak = Math.Max(peak, process.WorkingSet64);
            }
        }

        queue.Complete();
        await processor.ExecuteTask!.WaitAsync(limit.Token).ConfigureAwait(false);
        var elapsed = Stopwatch.GetElapsedTime(started);
        process.Refresh();
        peak = Math.Max(peak, process.WorkingSet64);
        if (completed != count || failures != 0)
        {
            throw new InvalidOperationException($"Completed {completed}/{count}, FIFO violations {failures}");
        }

        Array.Sort(times);
        double Ms(double percentile) => times[(int)Math.Ceiling(count * percentile) - 1] * 1000d / Stopwatch.Frequency;
        Console.WriteLine(FormattableString.Invariant($"engine={engine} fast={args.Contains("--fast", StringComparer.Ordinal)} http={http} updates={completed} workers={workers} chats={chats} FIFO_errors={failures} seconds={elapsed.TotalSeconds:F3} updates/s={count / elapsed.TotalSeconds:F0} p50_ms={Ms(.50):F3} p95_ms={Ms(.95):F3} p99_ms={Ms(.99):F3} start_RSS_MiB={startRam / 1048576d:F1} sampled_peak_RSS_MiB={peak / 1048576d:F1}"));
    }

    /// <summary>Serves every request without touching the network, for the engine path without --http.</summary>
    private sealed class NullHandler : HttpMessageHandler
    {
        private static readonly byte[] Body =
            """{"ok":true,"result":{"message_id":10000,"date":1700000000,"chat":{"id":1,"type":"private"},"text":"ok"}}"""u8.ToArray();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(Body),
            });
    }

    private static async Task<WebApplication> StartLocalApiAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        app.MapPost("/{bot}/sendMessage", async (HttpContext context) =>
        {
            await context.Request.Body.CopyToAsync(Stream.Null, context.RequestAborted).ConfigureAwait(false);
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(
                """{"ok":true,"result":{"message_id":10000,"date":1700000000,"chat":{"id":1,"type":"private"},"text":"ok"}}""",
                context.RequestAborted).ConfigureAwait(false);
        });
        await app.StartAsync().ConfigureAwait(false);
        return app;
    }
}
