# Release path

Three releases, each one shippable on its own. The line between them is *what a bot can drop*, not how
much code changed.

## 1.9 — Independent Engine Foundation

The engine, the contracts and the schedule layer stand alone; the runtime still runs on Telegram.Bot by
default and nothing breaks for an existing bot.

| Item | State |
|---|---|
| `cnet.contracts` — `IBotTransport` + 442 model types, no dependencies | done |
| `cnet.botapi` — 194 documented methods, source-generated JSON, AOT clean | done |
| Generated **typed** API over any `IBotTransport` (`BotTransportApi`, 152 methods) | done |
| `cnet.scheduling` — `Every`/`DailyAt`, fixed rate or fixed delay, misfire policies, graceful shutdown, optional distributed lock | done |
| `cnet.telegrambot` — compatibility adapter for `ITelegramBotClient` | done |
| Adapter AOT story stated precisely (own code clean; Telegram.Bot's converters are not) | done |
| Full Bot API 10.5 schema, deterministic regeneration, parity and coverage tests | done |

Exit criteria: `dotnet build -c Release` clean, the whole suite green, the engine publishing with zero
AOT warnings, and a live-token soak (never run yet — see "not proven" below).

## 2.0 — Fully Independent Runtime

The runtime stops being written against Telegram.Bot. This is a migration, not a rename: 80 public
members over 18 Telegram.Bot types, counted in [api-coupling.md](api-coupling.md). The order of work,
step by step, is in [MIGRATION-2.0.md](MIGRATION-2.0.md).

- Handler-facing types (`Update`, `Message`, `Chat`, `User`, keyboard markup, `ParseMode`) come from
  `Cnet.Contracts`.
- `CnetClient` sends through `IBotTransport`; the engine becomes one implementation of it.
- ~~Uploads grow a streaming member on the transport contract~~ — done: `IBotTransport.SendStreamAsync`,
  implemented by the engine and carried by the adapter.
- `cnet.telegrambot` becomes optional compatibility for handlers still typed against Telegram.Bot.
- Source-level compatibility where it is cheap: type aliases and overloads before renames.

Exit criteria: a bot compiled against 1.9 sources compiles against 2.0 with no changes beyond package
references, and the runtime's own package has no Telegram.Bot dependency at all.

## 2.1 — Production Hardening

- Distributed scheduling: a Redis `IScheduledJobLock` and a shared misfire ledger.
- Observability: scheduler and transport spans/metrics alongside the existing cnet metrics.
- Stress and soak: multi-hour runs at realistic rates, memory and connection behaviour under failures.
- Performance work driven by those runs rather than micro-benchmarks alone.

## Not proven yet

- A live-token soak has never been run; every stability claim so far rests on the suite and on
  simulated traffic.
- No package from 1.9 has been published; `cnet.botapi` has never shipped.
- Exactly-once dead-lettering across replicas and cross-replica FIFO are not implemented and are not
  claimed.
