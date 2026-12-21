# Changelog

All notable changes to this project are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [1.9.0-preview.1] - 2026-12-21

Experimental preview of the standalone Bot API engine and compatibility adapter.
The engine covers the checked-in 10.5 snapshot; comprehensive live Telegram
compatibility and production reliability have not been established. Polling may
skip unsupported updates without a sink. Redis stream trimming can remove pending
entries. Review the transport contracts before testing.

## [1.8.1] - 2026-12-21

### Changed

- Clarified benchmark measurements, methodology and upgrade guidance in the package and repository documentation.

## [1.8.0] - 2026-12-21

Targets .NET 10 LTS and Bot API 10.5, and reworks the per-update path against
measured benchmarks. The public API stays source compatible apart from the two
items under **Notes**.

### Added

- Optional `cnet.Compiler` analyzer and `MapGeneratedCommands()` for static
  command handlers. See [the compiler guide](docs/COMPILER.md).
- `UseLazyScopes()` for bots with singleton middleware. Scoped handlers resolve
  services from a per-update scope on demand.
- Per-chat FIFO within one hosted processor when `UseChatIsolation()` is enabled,
  including channels that acknowledge leased updates.
- **Native AOT support:** runtime packages use `IsAotCompatible` and the trim/AOT
  analyzer is clean, so AOT and trimming problems fail the build instead of a
  publish. Sessions, the Redis queue and the ASP.NET Core webhook use
  source-generated JSON. `samples/EchoBot` publishes to a single 20 MB binary
  that cold-starts in 0.17 s.
- **Per-chat isolation:** `UseChatIsolation()` guarantees two updates from the
  same chat never run concurrently, while different chats keep running in
  parallel across workers. Gates are refcounted and disappear when a chat goes
  quiet.
- **Tracing:** `CnetDiagnostics.ActivitySource` (source name `Cnet`) emits one
  `cnet.update` consumer span per processed update tagged with update id, update
  type and chat id. Zero cost when nobody listens.
- **Test suite and benchmarks:** `tests/Cnet.Tests` and
  `benchmarks/Cnet.Benchmarks` (BenchmarkDotNet, with a frozen copy of the 1.7.0
  hot path as a baseline). Method and numbers in `docs/PERFORMANCE.md`.
- `Session.GetAsync<T>`/`SetAsync<T>` overloads taking a `JsonTypeInfo<T>`, for
  AOT and trimming-safe session payloads.
- `IUpdateSource`: channels that need no acknowledgement let the processor read
  updates without building a lease object.
- `IFastOutboundThrottle`: optional companion interface so a throttle can offer a
  synchronously completing fast path. `OutboundThrottle` implements it, which
  keeps the common send allocation-free.

### Changed

- **.NET 9 → .NET 10 LTS** across all packages, and **Bot API 10.1 → 10.5** via
  `Telegram.Bot` 22.10.5.2. CI runs on .NET 10 and now executes the test suite.
- **Command routing allocates nothing when no command matches.**
  `CommandParser` parses into a `ref struct` over the original message text and
  the router resolves names through a span alternate lookup, so `Name` and
  `Arguments` strings are only created once a handler matches.
- **Callback routing is a prefix trie instead of a linear scan.** Longest-prefix
  matching no longer scales with the number of routes:

  | Routes | 1.7 linear scan | 1.8 trie |
  |---:|---:|---:|
  | 10 | 33.20 ns | 37.68 ns |
  | 100 | 157.64 ns | 40.60 ns |
  | 1000 | 1,460.49 ns | 46.29 ns |

- Cache pipelines by router and middleware instance array. Built-in guards
  can dispatch a command using a single context. Text replies pass state directly
  to the retry loop. See [performance results](docs/PERFORMANCE.md).
- **One retry policy instead of two.** `Telegram.Bot` also retries 429 responses inside its
  transport, so a rate-limited `SendTextAsync` produced `MaxSendAttempts × transport attempts`
  HTTP requests (9 with the defaults) and paid `retry_after` more than once. The transport retry is
  now off by default (`CnetOptions.Retry429InTransport` opts back in); measured 9 → 3 requests for
  one rate-limited send.
- **Handler registration is batched.** Registrations accumulate and are folded into a routing
  snapshot when first used. Benchmarking must include that initial snapshot construction.
- `InMemoryReplayGuard` shards its tracking set across 16 buckets to remove lock
  contention between workers.
- `AlbumContext.MessageIds` is computed once instead of on every access;
  `CnetClient.CopyManyAsync` and `SetCommandsAsync` no longer double-copy or
  LINQ-project their arguments.
- Dropped the redundant `System.Diagnostics.DiagnosticSource` package reference
  (it ships with .NET 10).

### Fixed

- **Session updates are atomic:** `ISessionStorage.UpdateAsync` lets
  `Session.SetStateAsync`/`SetAsync` read-modify-write without losing concurrent
  fields. `InMemorySessionStorage` serializes per key with striped locks,
  `RedisSessionStorage` uses a compare-and-set transaction, and the session
  object is cached per update context. Custom storages inherit a non-atomic
  default unless they override `UpdateAsync`.
- **Redis durability and cluster safety:** album add/claim and outbound-throttle
  reservation are single Lua scripts; update-channel pending claims paginate,
  ignore own and active consumers, isolate malformed payloads, and acknowledge
  without blocking reads; Redis keys for albums and throttles use `{album}` and
  `{throttle}` hash tags.
- **Bounded in-memory state:** `OutboundThrottle` uses a fixed 1000-bucket window
  and an LRU-capped chat table, and `InboundRateLimitState` caps tracked users
  and fails closed at capacity; expired entries are removed.
- **Retry and polling:** `RetryAfter` delays are clamped to 24 hours, transport
  backoff is capped at 30 seconds and overflow-safe, polling advances the offset
  only after enqueue, honors 429 `RetryAfter`, and uses exponential backoff on
  other failures.
- **Worker and album resilience:** update workers survive transient read
  failures, log acknowledgment failures, drain on shutdown, and isolate album
  flush failures per album. `GetMeAsync` is race-free and shares an in-flight
  request.
- **Webhooks and options:** webhook secret comparison is length-checked and
  constant-time; JSON/IO/cancellation errors map to 400/499 and queue failures
  to 503; registration retry honors cancellation. `CnetOptions`,
  `CnetRedisOptions` and `CnetWebhookOptions` validate invalid values at startup.
- **Routing and text safety:** router snapshots are copy-on-write for concurrent
  registration; middleware chains are cached per router via a weak table and
  survive context replacement; `TextCatalog` is thread-safe and formats in one
  pass; deep-link payloads are URL-escaped.

### Notes

Several things can require attention when upgrading:

- The packages now target `net10.0`; .NET 9 left support on 2026-11-09.
- `ParsedCommand` is a `ref struct`. It still exposes `Name` and `Arguments`, but
  it can no longer be stored in a field or captured by a lambda. Read it in place
  and copy the strings you need.
- `Session.GetAsync<T>`/`SetAsync<T>` carry `[RequiresUnreferencedCode]`, which
  only matters in trimmed/AOT builds; use the new `JsonTypeInfo<T>` overloads
  there.
- `TextCatalog.Get` formats placeholders in a single pass. Placeholder text
  produced by an argument value is no longer expanded recursively, and
  malformed or zero-padded placeholders stay literal.
- Invalid configuration now fails fast instead of being tolerated:
  `RetryExecutor.ExecuteAsync` rejects `maxAttempts < 1`,
  `InboundRateLimitState`/`RedisInboundRateLimiter` reject limits below 1,
  `OutboundThrottle` rejects negative intervals and an enabled throttle with a
  global rate below 1, and `CnetOptions`/`CnetRedisOptions`/`CnetWebhookOptions`
  validate their settings at startup.
- Redis album and throttle keys changed to the hash-tagged forms
  `{album}` and `{throttle}`. Album buffers and throttle windows are ephemeral,
  and the 1.7 keys carried TTLs, so they expire on their own — with one
  exception: 1.7 wrote its `cnet:album:due` index without any expiry, so that
  sorted set stays behind unread after an upgrade. Delete it once by hand.
- `CnetClient.EditCaptionAsync` and `EditReplyMarkupAsync` now pass through the
  outbound throttle, media sends use the fast throttle path, and
  `BuildDeepLinkAsync` URL-escapes the payload.
- `CnetOptions.RetryFailedLeasedUpdates` makes a handler failure leave the queue lease open, so a
  distributed channel redelivers the update instead of treating it as processed. Off by default so a
  poison update cannot loop forever.
- `ISessionStorage` gained a default `UpdateAsync`; implementations that do not
  override it keep non-atomic read-modify-write behavior.
- `CnetDiagnostics` and `CnetMeter` now report the assembly version (1.8.0)
  instead of hardcoded versions, and `FakeBotClient` returns a `BotFullInfo` for
  `GetMe` and `Message[]` for media groups.

`IUpdateChannel`, `UpdateLease`, `IOutboundThrottle`, `CallbackContext`'s
constructors and `OutboundThrottle`'s `IDisposable` contract are unchanged.

## [1.7.0] - 2026-07-09

### Added

- **Distributed album aggregation:** media-group buffering now runs through an
  `IAlbumStore`. With `UseRedis`, album parts that arrive on different
  instances are buffered in Redis and flushed together, so albums no longer
  require sticky sessions behind a load balancer.
- **cnet.testing** package: `BotTestHarness` drives commands, messages, and
  callbacks through your real handler pipeline with a `FakeBotClient`, and lets
  you assert on outgoing requests — no Telegram connection required.
- `samples/EchoBot`: a complete runnable bot showing commands, a session-based
  form, callbacks, keyboards, and rate limiting.

### Changed

- Album flushing moved to a background service polling the store, replacing the
  per-group timer.

## [1.6.0] - 2026-07-09

### Fixed

- **Durable queue correctness (critical):** the Redis update queue now
  acknowledges an update only after it is fully processed. A worker that
  crashes mid-processing leaves the update pending, and another instance
  reclaims it via `XCLAIM` after the idle window — no more lost updates. The
  in-memory queue uses the same lease model.
- **Webhook enqueue no longer fire-and-forget:** the webhook awaits the write
  and returns 503 if the queue is unavailable, instead of acknowledging an
  update that was never stored.
- Removed a dead semaphore and busy-loop leftovers from the Redis channel.

### Added

- **Distributed outbound throttle** (`UseRedis` replaces the throttle): the
  30 msg/s global and 1 msg/s per-chat limits are now enforced across all
  instances via Redis, so a fleet cannot collectively exceed Telegram's limits.
- **Distributed inbound rate limiting** via `UseRedisRateLimit(n)`.
- `IReplayGuard`, `IOutboundThrottle`, and `IInboundRateLimiter` abstractions
  so every protection can be swapped for a distributed implementation.
- Redis integration test suite covering durable delivery, stale-entry reclaim,
  cross-instance replay protection, and shared sessions.

### Changed

- `IUpdateChannel` now hands out an `UpdateLease` that is completed after
  successful processing, replacing the previous try-dequeue model.

## [1.5.0] - 2026-07-09

### Added

- **cnet.redis** package: durable update queue on Redis Streams (survives
  process crashes, shared across instances), distributed replay protection,
  and Redis-backed session storage. Enable with `builder.UseRedis(...)`.
- **cnet.metrics** package: OpenTelemetry-compatible metrics (updates received,
  processed, failed, and processing latency) via a standard
  `System.Diagnostics.Metrics` meter named `Cnet`. Enable with
  `builder.UseMetrics()`.
- `IReplayGuard` abstraction so replay protection can be swapped for a
  distributed implementation

## [1.4.0] - 2026-07-09

### Added

- `ctx.Bot` on every context: the raw `ITelegramBotClient` with all 180+ Bot
  API methods and full IntelliSense, one property away
- Wrapper methods for every common media and management operation: video,
  audio, voice, animation, video note, location, contact, poll, dice, media
  group, caption/markup edits, pin/unpin, ban/unban, get chat and chat member

## [1.3.0] - 2026-07-09

### Added

- Bot API 10.1 support: upgraded to Telegram.Bot 22.10.1.1, with convenience
  helpers `SendRichMessageAsync` and `AnswerJoinRequestQueryAsync`; all other
  10.1 methods are reachable through the raw client
- Comprehensive README: step-by-step installation, sessions/FSM, albums,
  middleware, rate limiting, webhooks, and a full configuration reference

## [1.2.2] - 2026-07-09

### Fixed

- Dedicated plain-Markdown package readme: NuGet.org strips HTML, so the
  package now ships a NuGet-compatible readme while the repository keeps the
  rich one

## [1.2.1] - 2026-07-09

### Fixed

- Package readme now renders correctly on NuGet.org: absolute logo and
  documentation links
- Added copyright metadata to package manifests

## [1.2.0] - 2026-07-09

### Added

- Rich context API on message and command contexts: `ReplyQuotedAsync`,
  `ReplyWithPhotoAsync`, `ReplyWithDocumentAsync`, `ReplyWithStickerAsync`,
  `ReactAsync`, `DeleteAsync`, `CopyToAsync`, `ForwardToAsync`, `TypingAsync`,
  and the `Text` shortcut that falls back to captions
- Rich callback context API: `EditTextAsync`, `DeleteMessageAsync`,
  `ReplyAsync`, `AlertAsync`
- `CnetClient.ForwardAsync` and `CnetClient.SendChatActionAsync`
- Repository metadata in package manifests and GitHub Packages publishing on
  release

## [1.1.0] - 2026-07-09

### Added

- Sessions and FSM: `Session()` with typed data and state, `OnState(...)`
  routing, pluggable `ISessionStorage` with in-memory default
- Proactive outbound throttle (30 msg/s global, 1 msg/s per chat), on by default
- Inbound per-user rate limiting via `UseRateLimit(...)`
- Media group aggregation via `OnAlbum(...)`
- Global error hook via `OnError(...)`
- Class-based handlers with constructor injection:
  `OnCommand<T>()`, `OnCallback<T>()`, `OnMessage<T>()`
- Filtered message handlers: `OnMessage(filter, handler)`
- Localization: `AddTexts(...)` catalog and `T(...)` keyed by user language
- File download helper `CnetClient.DownloadFileAsync`
- Package icon

### Fixed

- Transient network errors wrapped in `RequestException` are now retried
- Long polling applies backpressure instead of silently dropping updates when
  the queue is full
- HTTP connections are recycled (`PooledConnectionLifetime`), fixing stale DNS
  in long-running bots
- Callback queries that match no handler are automatically answered, so
  clients no longer show an endless loading spinner
- `PollingService` yields at startup so synchronous fast paths cannot block
  host startup
- Integer overflow in the outbound throttle on the first send to a chat
- Duplicate hosted services when `AddCnet`/`UsePolling` is called twice

### Changed

- `UpdatePipeline` builds its middleware chain once per scope instead of per
  update

## [1.0.0] - 2026-07-09

### Added

- Initial release: `CnetClient` with full Bot API access and automatic 429
  retry, command/callback/message routing, middleware pipeline with replay
  guard, bounded update queue with parallel workers, long polling, fluent
  keyboards, and ASP.NET Core webhook integration with secret-token validation
  and automatic registration

[1.7.0]: https://github.com/G6938/cnet/releases/tag/v1.7.0
[1.6.0]: https://github.com/G6938/cnet/releases/tag/v1.6.0
[1.5.0]: https://github.com/G6938/cnet/releases/tag/v1.5.0
[1.4.0]: https://github.com/G6938/cnet/releases/tag/v1.4.0
[1.3.0]: https://github.com/G6938/cnet/releases/tag/v1.3.0
[1.2.2]: https://github.com/G6938/cnet/releases/tag/v1.2.2
[1.2.1]: https://github.com/G6938/cnet/releases/tag/v1.2.1
[1.2.0]: https://github.com/G6938/cnet/releases/tag/v1.2.0
[1.1.0]: https://github.com/G6938/cnet/releases/tag/v1.1.0
[1.0.0]: https://github.com/G6938/cnet/releases/tag/v1.0.0
