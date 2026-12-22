![cnet](https://raw.githubusercontent.com/G6938/cnet/main/assets/logo-128.png)

# cnet

> Preview release: the independent engine, contracts, scheduler, and adapter are experimental.
> Live Telegram interoperability and extended soak testing have not been verified.
> Redis stream trimming can remove pending entries. The default runtime uses Telegram.Bot.

[![CI](https://img.shields.io/github/actions/workflow/status/G6938/cnet/ci.yml?branch=main&label=CI)](https://github.com/G6938/cnet/actions/workflows/ci.yml)
[![NuGet](https://img.shields.io/nuget/v/cnet.svg)](https://www.nuget.org/packages/cnet)
[![Downloads](https://img.shields.io/nuget/dt/cnet.svg)](https://www.nuget.org/packages/cnet)
[![License](https://img.shields.io/badge/license-MIT-blue.svg)](https://github.com/G6938/cnet/blob/main/LICENSE)
![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4.svg)
![Bot API 10.5](https://img.shields.io/badge/Bot%20API-10.5-2CA5E0.svg)

Telegram bot toolkit for .NET 10 with typed handlers, rate limiting, sessions,
polling, and webhooks. Telegram.Bot is the default transport; `cnet.telegrambot` switches the same
runtime onto cnet's own Bot API 10.5 engine without touching a handler.

## Quick start

```csharp
var builder = Host.CreateApplicationBuilder(args);

builder.Services
    .AddCnet(options => options.BotToken = builder.Configuration["BotToken"]!)
    .UseReplayGuard()
    .OnCommand("start", async cmd =>
    {
        var keyboard = Keyboard.Inline()
            .Row().Callback("Help", "help").Url("Site", "https://example.com")
            .Build();

        await cmd.ReplyAsync("<b>Hello!</b>", keyboard);
    })
    .OnCallback("help", async cb =>
    {
        await cb.AnswerAsync();
        await cb.EditTextAsync("Help text");
    })
    .OnMessage(async msg =>
    {
        await msg.TypingAsync();
        await msg.ReplyQuotedAsync("Echo: " + msg.Text);
    })
    .UsePolling();

await builder.Build().RunAsync();
```

For webhooks, add the `cnet.aspnetcore` package:

```csharp
builder.Services.AddCnetWebhook(options =>
{
    options.PublicUrl = "https://bot.example.com";
    options.Path = "/telegram/webhook";
    options.SecretToken = configuration["WebhookSecret"]!;
});

app.MapCnetWebhook();
```

## Transport

Two packages carry the Bot API layer, and the runtime is identical on both:

| Package | Role |
|---|---|
| `cnet.botapi` | Standalone Bot API 10.5 client: 194 documented methods, source-generated JSON, trim and Native AOT clean; also exposes the generated typed API over any `IBotTransport` |
| `cnet.contracts` | `IBotTransport` and the model set (442 types); no dependencies |
| `cnet.telegrambot` | Adapter that runs the runtime on that engine through `UseCnetTransport()` |
| `cnet.scheduling` | `IScheduledJob` on a hosted service: `Every` and `DailyAt` |

```csharp
builder.Services.AddCnet(options => options.BotToken = token).UseCnetTransport();
```

The engine route is the one that publishes for Native AOT with no warnings. The adapter's own code is
AOT-clean too, but it hands results to Telegram.Bot's models, whose polymorphic converters use
reflection — so an AOT build that touches those models still reports warnings from that assembly.

## Highlights

- Typed command, callback, message, and album handler contexts
- Automatic retry on 429 (`retry_after` respected); ambiguous transport failures are not retried by default
- Proactive outbound throttle: 30 msg/s global, 1 msg/s per chat, on by default
- Sessions and FSM with `OnState(...)` routing and pluggable storage
- Media-group aggregation: whole albums arrive as one event
- Inbound per-user rate limiting, replay protection, global error hook
- Class-based handlers with constructor injection
- Bounded update queue with backpressure
- Optional per-chat isolation and ordered processing within one hosted processor
- Wrappers for every common send and management operation, plus `ctx.Bot` for
  direct IntelliSense access to all 180+ Bot API 10.5 methods (rich messages,
  guardian bots, gifts, business accounts). Direct `ctx.Bot` calls use the active transport's own policy

## Performance

BenchmarkDotNet ShortRun measurements on Apple M5, .NET 10.0.5. The recorded
phase-one baseline and current lazy-scope measurements were run separately.
They include input allocation, replay protection, chat isolation, and an in-process test
client. They do not measure Telegram network latency or process RAM.

| Workload | Phase one | Current | Change |
|---|---:|---:|---:|
| Command without reply, allocated | 1,016 B | 472 B | -53.5% |
| Command with reply, allocated | 2,728 B | 1,896 B | -30.5% |

The baseline is a historical recording. See the [performance report](https://github.com/G6938/cnet/blob/main/docs/PERFORMANCE.md)
for the exact version, graph, limitations, and commands to reproduce the current measurements.

## Documentation

- [Repository and full documentation](https://github.com/G6938/cnet)
- [Changelog](https://github.com/G6938/cnet/blob/main/CHANGELOG.md)
- [Contributing guide](https://github.com/G6938/cnet/blob/main/CONTRIBUTING.md)
- [Security policy](https://github.com/G6938/cnet/blob/main/SECURITY.md)

## License

Released under the [MIT License](https://github.com/G6938/cnet/blob/main/LICENSE).
Telegram is a trademark of Telegram FZ-LLC; this project is independent and
not affiliated with or endorsed by Telegram.
