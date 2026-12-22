<p align="center"><img src="https://raw.githubusercontent.com/G6938/cnet/main/assets/logo.png" width="140" alt="cnet"></p>

<h1 align="center">cnet</h1>

<p align="center">
  <a href="https://github.com/G6938/cnet/actions/workflows/ci.yml"><img src="https://img.shields.io/github/actions/workflow/status/G6938/cnet/ci.yml?branch=main&label=CI" alt="CI"></a>
  <a href="https://www.nuget.org/packages/cnet"><img src="https://img.shields.io/nuget/v/cnet.svg" alt="NuGet"></a>
  <a href="https://www.nuget.org/packages/cnet"><img src="https://img.shields.io/nuget/dt/cnet.svg" alt="Downloads"></a>
  <a href="https://github.com/G6938/cnet/blob/main/LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue.svg" alt="License"></a>
  <img src="https://img.shields.io/badge/.NET-10.0-512BD4.svg" alt=".NET 10">
  <img src="https://img.shields.io/badge/Bot%20API-10.5-2CA5E0.svg" alt="Bot API 10.5">
  <img src="https://img.shields.io/badge/Native%20AOT-ready-3DDC84.svg" alt="Native AOT ready">
</p>

<p align="center">
  A Telegram bot toolkit for .NET 10. Strongly typed handlers, built-in flood
  control and automatic retry, per-chat isolation, sessions and FSM,
  media-group aggregation, long polling, and hardened webhooks — with full
  access to the latest Telegram Bot API and a Native AOT friendly core.
</p>

---

## Table of contents

- [Why cnet](#why-cnet)
- [Packages](#packages)
- [Installation](#installation)
- [Your first bot in 5 minutes](#your-first-bot-in-5-minutes)
- [Handlers](#handlers)
- [Sending messages](#sending-messages)
- [Keyboards](#keyboards)
- [Sessions and multi-step forms (FSM)](#sessions-and-multi-step-forms-fsm)
- [Albums (media groups)](#albums-media-groups)
- [Scheduled jobs](#scheduled-jobs)
- [Middleware](#middleware)
- [Rate limiting and flood control](#rate-limiting-and-flood-control)
- [Error handling](#error-handling)
- [Localization](#localization)
- [Webhooks (production)](#webhooks-production)
- [Full Bot API access](#full-bot-api-access)
- [Bot API 10.5 support](#bot-api-105-support)
- [Scaling to multiple instances](#scaling-to-multiple-instances)
- [Metrics](#metrics)
- [Tracing](#tracing)
- [Performance](#performance)
- [Testing](#testing)
- [Release path](#release-path)
- [Configuration reference](#configuration-reference)
- [Contributing](#contributing)
- [License](#license)

## Why cnet

cnet is built around three ideas:

- **Typed turns.** Each interaction has its own handler and its own context
  with exactly the operations it supports — a command handler, a callback
  handler, a message handler. The compiler rules out mistakes before the bot
  runs.
- **Production plumbing in the core.** Outbound throttling, 429 retry, a
  bounded queue with back-pressure, replay protection, and graceful shutdown
  are built in and on by default — not left to plugins or to you.
- **No ceiling.** Anything the toolkit does not wrap is one call away with the
  same retry policy through `Client.ExecuteAsync` or the raw
  `ITelegramBotClient`.

## Packages

| Package | Purpose |
|---|---|
| `cnet` | Core toolkit: client, routing, pipeline, sessions, polling |
| `cnet.contracts` | `IBotTransport` plus the model set: 416 generated types and the update/message/chat/user shapes |
| `cnet.botapi` | Standalone Bot API 10.5 client: 194 methods, source-generated JSON, AOT clean |
| `cnet.telegrambot` | Runs the runtime on the engine instead of Telegram.Bot |
| `cnet.aspnetcore` | ASP.NET Core webhook endpoint |
| `cnet.redis` | Durable queue, distributed replay guard, shared sessions |
| `cnet.scheduling` | Periodic and daily jobs on one hosted service |
| `cnet.metrics` | OpenTelemetry-compatible metrics |
| `cnet.testing` | Test harness: drive handlers with a fake client |

## Installation

### 1. Create a project

```bash
dotnet new worker -n MyBot
cd MyBot
```

### 2. Add the package

```bash
dotnet add package cnet
```

For webhooks (optional), also add:

```bash
dotnet add package cnet.aspnetcore
```

### 3. Get a bot token

Open [@BotFather](https://t.me/BotFather) in Telegram, send `/newbot`, and
copy the token it gives you (looks like `123456:ABC-DEF...`).

### 4. Store the token safely

Never hardcode the token. Use user secrets in development:

```bash
dotnet user-secrets init
dotnet user-secrets set "BotToken" "123456:ABC-DEF..."
```

In production, use an environment variable named `BotToken`.

## Your first bot in 5 minutes

`Program.cs`:

```csharp
using Cnet.DependencyInjection;

var builder = Host.CreateApplicationBuilder(args);

builder.Services
    .AddCnet(options => options.BotToken = builder.Configuration["BotToken"]!)
    .UseReplayGuard()
    .OnCommand("start", async cmd =>
    {
        await cmd.ReplyAsync("<b>Welcome!</b> Send me anything.");
    })
    .OnMessage(async msg =>
    {
        await msg.ReplyQuotedAsync("You said: " + msg.Text);
    })
    .UsePolling();

await builder.Build().RunAsync();
```

Run it:

```bash
dotnet run
```

Message your bot on Telegram — it replies. That is a complete, production-grade
bot: throttled, retried, and crash-resistant out of the box.

## Handlers

Register handlers on the builder. Each receives a typed context.

```csharp
services.AddCnet(o => o.BotToken = token)
    .OnCommand("help", cmd => cmd.ReplyAsync("Help text"))            // /help
    .OnCommand("echo", cmd => cmd.ReplyAsync(cmd.Arguments))          // /echo hi -> "hi"
    .OnCallback("buy:", cb => cb.AnswerAsync("Bought " + cb.Payload)) // callback_data "buy:42"
    .OnMessage(msg => msg.ReplyAsync("Got it"))                       // any non-command message
    .OnUpdate(UpdateType.MyChatMember, u => Task.CompletedTask);      // raw update by type
```

### Class-based handlers with dependency injection

For larger bots, put each handler in its own class and inject services:

```csharp
public sealed class StartHandler(IUserRepository users) : ICommandHandler
{
    public static string Command => "start";

    public async Task HandleAsync(CommandContext cmd)
    {
        await users.EnsureAsync(cmd.UserId);
        await cmd.ReplyAsync("Welcome back!");
    }
}

services.AddCnet(o => o.BotToken = token).OnCommand<StartHandler>();
```

The handler is resolved from a fresh DI scope per update, so scoped services
such as a `DbContext` work as expected.

## Sending messages

Every message and command context exposes shortcuts (all throttled and
retried):

```csharp
await msg.ReplyAsync("plain reply");
await msg.ReplyQuotedAsync("reply that quotes the user's message");
await msg.ReplyWithPhotoAsync("https://example.com/cat.jpg", caption: "A cat");
await msg.ReplyWithDocumentAsync(fileId);
await msg.ReplyWithStickerAsync(stickerFileId);
await msg.ReactAsync("🔥");
await msg.TypingAsync();
await msg.DeleteAsync();
await msg.CopyToAsync(otherChatId);
await msg.ForwardToAsync(otherChatId);
```

Every context exposes `Client`, the full-featured sender with wrappers for
every common media type — all throttled and retried:

```csharp
await msg.Client.SendTextAsync(chatId, "<b>bold</b>");
await msg.Client.SendPhotoAsync(chatId, url, caption: "hi");
await msg.Client.SendVideoAsync(chatId, url);
await msg.Client.SendAudioAsync(chatId, url);
await msg.Client.SendVoiceAsync(chatId, url);
await msg.Client.SendAnimationAsync(chatId, url);
await msg.Client.SendDocumentAsync(chatId, url);
await msg.Client.SendLocationAsync(chatId, 35.7, 51.4);
await msg.Client.SendContactAsync(chatId, "+1555", "Sam");
await msg.Client.SendPollAsync(chatId, "Best?", ["A", "B", "C"]);
await msg.Client.SendDiceAsync(chatId, "🎲");
await msg.Client.EditTextAsync(chatId, messageId, "edited");
await msg.Client.PinAsync(chatId, messageId);
await msg.Client.BanAsync(chatId, userId);
```

## Keyboards

```csharp
var inline = Keyboard.Inline()
    .Row().Callback("👍", "vote:up").Callback("👎", "vote:down")
    .Row().Url("Website", "https://example.com")
    .Build();

await msg.ReplyAsync("Vote:", inline);

var reply = Keyboard.Reply()
    .Row().Button("Contact").Button("Location")
    .OneTime()
    .Build();
```

## Sessions and multi-step forms (FSM)

A session stores per-user state and typed data. Combine it with `OnState` to
build forms:

```csharp
services.AddCnet(o => o.BotToken = token)
    .OnCommand("register", async cmd =>
    {
        await cmd.Session().SetStateAsync("awaiting_name");
        await cmd.ReplyAsync("What is your name?");
    })
    .OnState("awaiting_name", async msg =>
    {
        await msg.Session().SetAsync("name", msg.Text);
        await msg.Session().SetStateAsync("awaiting_age");
        await msg.ReplyAsync("How old are you?");
    })
    .OnState("awaiting_age", async msg =>
    {
        var name = await msg.Session().GetAsync<string>("name");
        await msg.Session().ClearAsync();
        await msg.ReplyAsync($"Thanks {name}, you are {msg.Text}.");
    })
    .UsePolling();
```

The default storage is in-memory. Implement `ISessionStorage` (for example on
Redis) and register it to share sessions across instances.

## Albums (media groups)

Telegram delivers each photo of an album as a separate update. cnet buffers
them and hands you the whole group at once:

```csharp
services.AddCnet(o => o.BotToken = token)
    .OnAlbum(async album =>
    {
        await album.Client.CopyManyAsync(archiveChatId, album.ChatId, album.MessageIds);
    })
    .UsePolling();
```

## Scheduled jobs

Periodic work — a daily digest, a cache refresh, a cleanup — is a job plus a
schedule, not a `Timer` in `Program.cs`:

```csharp
services.AddCnetScheduling();

services.AddJob<CleanupJob>(JobSchedule.DailyAt(new TimeOnly(3, 30)));

public sealed class CleanupJob(CnetClient client) : IScheduledJob
{
    public Task RunAsync(CancellationToken cancellationToken)
        => client.DeleteMessageAsync(chatId, messageId, cancellationToken);
}
```

The schedule is computed in UTC, a job's services are resolved per run so it can
take scoped dependencies, a failure is logged and counted without moving the next
run, and a job still running is never started a second time.

What happens around failure is explicit, because it is what production actually hits:

| Situation | Behaviour |
|---|---|
| Process was down for several slots | `MisfirePolicy`: `Skip` (default), `RunOnce`, or `CatchUp` bounded by `MaxCatchUpRuns` |
| Interval semantics | `JobTiming.FixedRate` keeps the beat, `JobTiming.FixedDelay` waits for the run to finish |
| Host is stopping | `ShutdownTimeout` waits for running jobs, then cancels them through their token |
| A run hangs | `JobTimeout` cancels it cooperatively; the failure is logged and counted |
| Several replicas | Register an `IScheduledJobLock`; the default is in-process, so one instance runs each slot |
| Clock changes | Intervals are computed in UTC, timeouts by the monotonic clock |

## Middleware

Middleware runs for every update before routing:

```csharp
public sealed class LoggingMiddleware(ILogger<LoggingMiddleware> logger) : IUpdateMiddleware
{
    public async Task InvokeAsync(UpdateContext context, UpdateStep next)
    {
        logger.LogInformation("Update {Id}", context.Update.Id);
        await next(context);
    }
}

services.AddCnet(o => o.BotToken = token).Use<LoggingMiddleware>();
```

`UseReplayGuard()` adds built-in protection against duplicate updates.

## Rate limiting and flood control

Two independent protections:

```csharp
services.AddCnet(o =>
    {
        o.BotToken = token;
        // Outbound throttle (on by default): never exceed Telegram's send limits.
        o.EnableOutboundThrottle = true;   // 30 msg/s global, 1 msg/s per chat
    })
    // Inbound: drop updates from a user who exceeds 20 per minute.
    .UseRateLimit(20);
```

Outbound throttling paces your sends *before* they hit Telegram, so you avoid
429 responses instead of merely retrying them.

## Error handling

```csharp
services.AddCnet(o => o.BotToken = token)
    .OnError(async error =>
    {
        logger.LogError(error.Exception, "Update {Id} failed", error.Update.Update.Id);
        // Optionally notify the user or an admin channel.
    });
```

Unhandled exceptions in a handler are logged and passed to every registered
error handler; they never crash the worker.

## Localization

```csharp
services.AddCnet(o => o.BotToken = token)
    .AddTexts(texts =>
    {
        texts.FallbackLocale = "en";
        texts.Add("en", "welcome", "Welcome, {0}!");
        texts.Add("es", "welcome", "Welcome, {0}!");
    })
    .OnCommand("start", cmd => cmd.ReplyAsync(cmd.T("welcome", cmd.From.FirstName)));
```

`T(...)` picks the text for the user's Telegram language, falling back to the
default locale.

## Webhooks (production)

Polling is fine for development. For production, use webhooks with the
`cnet.aspnetcore` package:

```csharp
using Cnet.AspNetCore;
using Cnet.DependencyInjection;

var builder = WebApplication.CreateBuilder(args);

builder.Services
    .AddCnet(o => o.BotToken = builder.Configuration["BotToken"]!)
    .OnCommand("start", cmd => cmd.ReplyAsync("Hi"));

builder.Services.AddCnetWebhook(o =>
{
    o.PublicUrl = "https://bot.example.com";              // your public HTTPS URL
    o.Path = "/telegram/webhook";
    o.SecretToken = builder.Configuration["WebhookSecret"]!; // random 32+ char string
});

var app = builder.Build();
app.MapCnetWebhook();
app.Run();
```

The webhook is registered with Telegram automatically at startup, validates
the secret token in constant time, and rejects forged requests. For local
testing, expose your machine with a tunnel such as
[cloudflared](https://developers.cloudflare.com/cloudflare-one/connections/connect-networks/)
and use that URL as `PublicUrl`.

## Full Bot API access

cnet wraps the common operations; everything else is one call away with the
same automatic retry:

Every context exposes `Bot` — the raw `ITelegramBotClient` with all 194
documented Bot API 10.5 methods and full IntelliSense:

```csharp
// Direct access to any method, with IntelliSense on the Bot property:
await msg.Bot.SendGame(chatId, "my_game");
await msg.Bot.CreateForumTopic(chatId, "General");
await msg.Bot.SendGift(userId, giftId);

// Or wrap any call in the automatic retry policy:
await msg.Client.ExecuteAsync((bot, ct) => bot.SendDice(chatId, cancellationToken: ct));
```

## Bot API 10.5 support

The default transport is the latest `Telegram.Bot`, so **every Bot API 10.5
feature is available**, including the June 2026 "Markup Revolution" and
Guardian Bots. `cnet.botapi` carries the same surface as cnet's own client —
194 documented methods and 442 model types generated from the reference — and
`cnet.telegrambot` runs the identical runtime on it:

```csharp
builder.Services
    .AddCnet(options => options.BotToken = token)
    .UseCnetTransport()   // needs the cnet.telegrambot package
    .OnCommand("start", cmd => cmd.ReplyAsync("Hi"));
```

Handlers, routing, sessions and the queue do not change between the two; only
the transport does. Convenience helpers are provided for the headline
additions:

```csharp
// Rich messages: headings, lists, tables, LaTeX, media blocks, quotes, and more.
await msg.Client.SendRichMessageAsync(chatId, richMessage);

// Guardian bots: answer a join-request query (approve / decline / custom result).
await msg.Client.AnswerJoinRequestQueryAsync(queryId, "approved");
```

Anything not yet wrapped — rich message drafts for streaming, poll option
links, chat-join Mini Apps — is reachable through `Client.Raw`:

```csharp
await msg.Client.ExecuteAsync((bot, ct) =>
    bot.SendChatJoinRequestWebApp(chatId, userId, webAppQueryId, cancellationToken: ct));
```

Supported 10.1+ capabilities include multi-level headings, lists and task
lists, deeply nested inline formatting (spoiler, code, subscript,
superscript), tables, media blocks, block and pull quotes, collapsible
details, anchors, full LaTeX, maps, collages, slideshows, guardian-bot join
queries, and poll option media links.

## Scaling to multiple instances

For a bot that runs behind a load balancer or survives restarts without losing
updates, add `cnet.redis`. It replaces the in-memory queue with a durable Redis
Stream, shares replay protection and sessions across every instance, and keeps
unacknowledged updates until they are processed:

```csharp
using Cnet.Redis;

builder.Services
    .AddCnet(o => o.BotToken = token)
    .UseRedis(r => r.ConnectionString = "localhost:6379")
    .UseReplayGuard()
    .UseRedisRateLimit(20)
    .OnCommand("start", cmd => cmd.ReplyAsync("Hi"));
```

`UseRedis` upgrades three things to be safe across a fleet:

- **Durable queue** — updates live in a Redis Stream and are acknowledged only
  after processing; a crashed worker's updates are reclaimed by another
  instance, so nothing is lost.
- **Distributed outbound throttle** — the 30 msg/s global and 1 msg/s per-chat
  limits are enforced across every instance, so the fleet as a whole never
  exceeds Telegram's limits.
- **Shared replay protection and sessions** — one Redis, one source of truth.

With `UseRedis`, album aggregation is distributed too: parts arriving on
different instances are buffered in Redis and delivered together, so `OnAlbum`
works behind a load balancer without sticky sessions.

## Metrics

Add `cnet.metrics` to expose standard counters and a latency histogram under
the `Cnet` meter, ready for OpenTelemetry or `dotnet-counters`:

```csharp
using Cnet.Metrics;

builder.Services
    .AddCnet(o => o.BotToken = token)
    .UseMetrics();
```

Metrics: `cnet.updates.received`, `cnet.updates.processed`,
`cnet.updates.failed`, and `cnet.update.duration` (ms).

## Tracing

Every processed update runs inside an `Activity` on the `Cnet` activity source
(`cnet.update`, consumer span) tagged with `cnet.update.id`,
`cnet.update.type`, and `cnet.chat.id`. Add `CnetDiagnostics.ActivitySource`
to your OpenTelemetry tracer to get traces alongside your own spans — with no
listener registered the instrumentation costs nothing.

## Command generation and processing order

The optional [cnet.Compiler](docs/COMPILER.md) analyzer discovers static
`[BotCommand("start")]` methods in the bot project. Register them once with
`.MapGeneratedCommands()`. [EchoBot](samples/EchoBot/Program.cs) combines
a generated command with manual handlers.

With `.UseChatIsolation()`, one hosted processor reads updates in dequeue order
and runs one update at a time for each known chat, through middleware, handler,
scope disposal and acknowledgement. Other chats can use the remaining workers.
The scheduler limits outstanding work to the worker count plus at most 256
queued items. No ordering is promised across replicas, Redis redeliveries,
updates without a chat key, or direct calls to the pipeline. Order follows the
queue, even if update IDs are out of sequence.

`.UseLazyScopes()` defers scope creation until a handler accesses `Services`.
It requires singleton middleware, router and client. Scoped handlers remain
supported. Keep the default eager scope for scoped middleware. Each scope is
disposed after its update.

## Performance

The following measurements compare the recorded phase-one pipeline with the
current lazy-scope pipeline. Both include creation of an update, chat isolation,
replay protection and an in-process test client. Lower is better. The baseline
is a historical recording, not an executable 1.7 benchmark in this repository.

```mermaid
xychart-beta
    title "Allocated bytes per update"
    x-axis ["Command, no reply", "Command, reply"]
    y-axis "Bytes" 0 --> 3000
    bar [1016, 2728]
    bar [472, 1896]
```

The first bar in each group is the phase-one measurement; the second is the
current measurement. The exact values are listed below for accessible reading
and machine extraction.

| Workload | Phase one | Current | Allocation change |
|---|---:|---:|---:|
| Command without reply | 1,016 B/update | 472 B/update | -53.5% |
| Command with reply | 2,728 B/update | 1,896 B/update | -30.5% |

For context, the current ShortRun measured 354.6 ns per command without a
reply and 1,112.2 ns with a reply. The latter had a wide confidence
interval and should not be used to claim a speedup. Measurements were taken
on an Apple M5 with .NET 10.0.5 and BenchmarkDotNet 0.15.8, with three warmup
and three measured iterations. They report managed allocations in a local
benchmark workload; they do not measure Telegram network latency or process RAM.

Reproduce the current measurement with:

```bash
dotnet run -c Release --project benchmarks/Cnet.Benchmarks -- \
  --filter '*PipelineBenchmarks.LazyCommandRouteOnly*' '*PipelineBenchmarks.LazyCommandUpdate*' \
  --job short --iterationTime 160
```

See [measurements and reproduction commands](docs/PERFORMANCE.md) for
dispatch costs, the direct Telegram.Bot comparison and load tests with a local
HTTP endpoint. These tests run without Telegram credentials.

## Testing

Add `cnet.testing` and drive your real handlers without a Telegram connection:

```csharp
await using var harness = new BotTestHarness(services =>
    services.AddCnet(o => o.BotToken = "test")
        .OnCommand("start", cmd => cmd.ReplyAsync("hello")));

await harness.SendCommandAsync("start");

Assert.Equal("hello", harness.Bot.SentMessages.Single().Text);
```

`harness.Bot.Requests` holds every outgoing API call for assertions, and
`SendTextAsync` / `SendCallbackAsync` let you simulate any interaction,
including multi-step session forms.

A complete runnable example lives in
[`samples/EchoBot`](https://github.com/G6938/cnet/tree/main/samples/EchoBot).

## Configuration reference

`CnetOptions`:

| Option | Default | Description |
|---|---|---|
| `BotToken` | — | Required. Token from @BotFather. |
| `ApiBaseUrl` | Telegram | Override for a local Bot API server. |
| `UpdateQueueCapacity` | 10000 | Bounded queue size before back-pressure. |
| `WorkerConcurrency` | 8 | Parallel update-processing workers. |
| `MaxSendAttempts` | 3 | Retry attempts per API call. |
| `PollingTimeoutSeconds` | 50 | Long-poll timeout. |
| `EnableOutboundThrottle` | true | Pace outgoing messages within Telegram limits. |
| `OutboundGlobalPerSecond` | 30 | Global send rate cap. |
| `OutboundPerChatIntervalMilliseconds` | 1000 | Minimum gap between sends to one chat. |
| `AlbumFlushDelayMilliseconds` | 1500 | How long to buffer a media group. |
| `AllowedUpdates` | all | Update types to receive. |
| `DropPendingUpdates` | false | Discard backlog on startup. |

## Release path

Three releases, each shippable on its own:

| Release | What it means for you | State |
|---|---|---|
| **1.9 — Independent Engine Foundation** | `cnet.contracts`, `cnet.botapi` and `cnet.scheduling` stand alone; a generated typed API sits over any `IBotTransport`; the runtime keeps running on Telegram.Bot by default. | Feature complete, awaiting final review |
| **2.0 — Fully Independent Runtime** | The runtime's handler-facing types move to `cnet.contracts` and sending goes through the transport contract, so `cnet` no longer depends on Telegram.Bot. The adapter becomes optional compatibility. | Planned — 80 public members over 18 types |
| **2.1 — Production Hardening** | Distributed scheduling, observability for scheduler and transport, and multi-hour soak testing at realistic rates. | Planned |

Details, exit criteria and the open items: [docs/ROADMAP.md](docs/ROADMAP.md).

## Contributing

Contributions are welcome. See the
[contributing guide](https://github.com/G6938/cnet/blob/main/CONTRIBUTING.md)
for development setup and standards, and the
[security policy](https://github.com/G6938/cnet/blob/main/SECURITY.md) for
reporting vulnerabilities privately.

## License

Copyright (c) 2026 The cnet Authors and contributors. Released under the
[MIT License](https://github.com/G6938/cnet/blob/main/LICENSE).

Telegram is a trademark of Telegram FZ-LLC. This project is an independent,
community-maintained library and is not affiliated with, sponsored, or
endorsed by Telegram.
