# Changelog

All notable changes to this project are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [1.9.1-preview.2] - 2026-12-22

Experimental release. The independent engine and adapter need further compatibility and
reliability validation; see [the release roadmap](docs/ROADMAP.md).

Engine 1.9: an independent Bot API client under `src/Cnet.BotApi`, an adapter that runs the current
runtime on it, and the tests that hold both to the same bytes.

### Added

- **`Cnet.Contracts`** — the layer boundary as its own package: `IBotTransport` (`SendRawAsync`,
  `DownloadFileAsync`, `SupportsLocalServer`) plus the whole model set, 416 generated types and the
  hand-written `BotUpdate`/`BotMessage`/`BotChat`/`BotUser`/`BotCallbackQuery` shapes. The engine and
  the runtime both reference it, so a transport can be swapped without dragging Telegram.Bot along.
- **`Cnet.Scheduling`** — `IScheduledJob` with `JobSchedule.Every` (`JobTiming.FixedRate` or
  `FixedDelay`) and `DailyAt`, run by one hosted service that keeps the UTC rhythm, resolves each job
  from a fresh scope, never starts the same job twice, and counts failures instead of stopping. It
  handles the cases production hits: `MisfirePolicy` (`Skip`/`RunOnce`/`CatchUp` with
  `MaxCatchUpRuns`), `MisfireThreshold`, `ShutdownTimeout` that waits for running jobs before
  cancelling them, a cooperative `JobTimeout`, and an `IScheduledJobLock` seam for running one schedule
  across replicas (in-process by default).
- **Streaming on the transport contract** — `IBotTransport.SendStreamAsync(method, fileField,
  parameters, content, fileName)` sends a multipart request whose parameters are a JSON object and
  whose file is its own part. The engine implements it, the adapter carries it, and a caller holding
  only the contract can upload without touching a concrete client.
- **`AdapterModelFidelity`** — the adapter now defaults to `Full`: a message is re-read from its payload
  so `photo`, `entities`, `reply_to_message` and the rest reach a handler. `Fast` copies only the fields
  the runtime routes on; measured throughput is the same within noise, so the safe option is the
  default and the choice is still yours.
- **Independent benchmark floor** — `--stress … --raw` measures the same work with no framework (parse,
  serialise, parse), so the load table can say what the pipeline costs against what JSON costs.
- **Typed transport API** — `BotTransportApi`, generated from the same schema, lays the 152 typed
  methods over any `IBotTransport`, so a caller holding only the transport contract never deals in
  method names or hand-written JSON. Methods that carry a local file stay on `BotClient`, where the
  request can stream.
- **Message fidelity through the adapter** — a message is now converted over JSON using its own
  extension data, so `photo`, `entities`, `reply_to_message` and the other fields the runtime does not
  route on reach the handler instead of being dropped by a field-by-field copy.
- **Adapter AOT** — the raw path binds requests and responses through Telegram.Bot's
  `JsonBotSerializerContext` and refuses a file-carrying request by walking metadata rather than
  reflection. cnet's own call sites now publish with zero IL warnings, and an AOT probe runs a full
  `getUpdates`/`sendMessage` round trip; Telegram.Bot's own polymorphic converters remain
  reflection-based and are documented as such.
- **`Cnet.BotApi`** — a dependency-free Bot API client with source-generated JSON, covering every
  call `CnetClient` exposes: `getMe`, `getUpdates`, `sendMessage`, `editMessageText`, media sends
  (`sendPhoto`, `sendDocument`, `sendSticker`), `copyMessage`, `deleteMessage`,
  `answerCallbackQuery`, `sendChatAction`, `setMessageReaction`, `getFile` and download,
  `setWebhook`/`deleteWebhook`.
- **`Cnet.TelegramBot`** — `ITelegramBotClient` implemented over that engine, plus `UseCnetTransport()`
  so the runtime can run on either transport by changing one builder call. It ships as a package;
  `CnetTransport.TelegramBot` stays the default.
- **Wire parity tests** — the engine and Telegram.Bot are driven against the same recording handler
  and their request bodies compared with properties sorted. This caught three fields the first
  adapter draft dropped (`parse_mode`, `reply_markup`, `reply_parameters`) and one spurious
  `disable_notification`.
- **Second messaging batch**: `forwardMessage`, `forwardMessages`, `copyMessages`, `sendVideo`,
  `sendAudio`, `sendVoice`, `sendAnimation`, `sendLocation`, `sendContact`, `editMessageCaption`,
  `pinChatMessage`, `unpinChatMessage`, each with a fixture and a wire-parity check against
  Telegram.Bot.
- **Administration batch**: `getChat`, `getChatMember`, `getChatAdministrators`, `getChatMemberCount`,
  `banChatMember`, `unbanChatMember`, `restrictChatMember`, `promoteChatMember`, `leaveChat`,
  `setChatTitle`, `setChatDescription`, `createChatInviteLink`, with `BotChatMember`,
  `BotChatAdminRights`, `BotChatPermissions` and `BotChatInviteLink` models.
- **Multipart uploads**: `sendPhoto`/`sendDocument`/`sendSticker` accept a seekable stream and send it
  as a file part; the stream is left open for the caller.
- **Albums and keyboard-only edits**: `sendMediaGroup` (2–10 items) and `editMessageReplyMarkup`.
- **Error contract**: the adapter translates the engine's `BotApiException` into Telegram.Bot's
  `ApiRequestException`, keeping `retry_after`, so the runtime's 429 back-off works on both transports.
- **Golden fixtures** for updates, responses and errors, shared with the benchmarks.
- `Update`/`Message`/`User`/`Chat`/`CallbackQuery` contracts with `[JsonExtensionData]`: unmodelled
  fields survive a round trip instead of being lost.

### Fixed

- `BotClient.SendRawAsync("getMe")` and every other parameterless raw send threw
  `InvalidOperationException` from the JSON writer, because a missing parameter object reached the
  wire as an undefined `JsonElement`. It now goes out as `{}` — found by the transport-contract test.

### Changed

- The model types moved from `Cnet.BotApi` into `Cnet.Contracts` (namespace `Cnet.Contracts`), and the
  engine, adapter, runtime, tests and benchmarks take them in through a project-level `using`.
- `Cnet.BotApi`'s package id is `cnet.botapi`, matching the rest of the suite (it was `cnet.BotApi`
  and had never been published).

### Schema

- **`schema/telegram-bot-api-10.5.json`** — the Bot API 10.5 reference as data: 194 methods, 997
  parameters, 442 types and 1 992 fields, extracted by `schema/extract.py` (which has a `--check` mode
  against the live docs). The target surface is now counted from Telegram's reference rather than
  from another library's assembly, which is why the old "206 methods / 507 types" numbers were
  replaced.
- **Three guards** (`SchemaCoverageTests`): every engine method is documented, every serialised
  request field is a documented parameter, every modelled field is a documented field.
- **`schema/gen.py`** — renders a request record from the snapshot and verifies the handwritten ones
  (`--check-covered`: 8 of 8 match); parameters whose type has no agreed mapping are reported, not
  guessed.

### Coverage

- **Every documented method is callable: 194 of 194.** `schema/emit.py` generates the 152 methods the
  engine does not write by hand (`src/Cnet.BotApi/Generated/BotApi.Generated.cs`), from the checked-in
  snapshot, with documented parameter names and order (chat_id first).
- Generated signatures are fully typed: 806 parameters (654 without `CancellationToken`) and 152
  results, none of them `JsonElement`, with the documented required parameters enforced as required
  and the documented names kept.
- `EveryDocumentedMethodIsCallable` fails the build if the snapshot grows and the generator is not
  re-run.
- **A fixture per method** (`schema/fixtures.py`, 194 files) and `EveryMethodTests`, which calls every
  documented method against its own fixture: all 194 send to the right endpoint and parse the result.
- **Native AOT**: `Cnet.BotApi` publishes with zero trim/AOT warnings and a 5.6 MB native binary runs
  both a typed call and a raw-result call.

### Runtime on the engine

- **`MiddlewareEditsAndDeletesTravelThroughTheEngine`** runs a command through a middleware, a chat
  action, a reply, an edit and a delete against the engine transport and asserts the four requests that
  reach the wire — the runtime's own behaviour, not just the client's.

### Redis payload migration

- **Every Redis value is versioned**: updates are written as `{"v":1,"u":{…}}` and album items as
  `{"v":1,"m":{…}}`. Reads accept the envelope and the pre-1.8 bare payload, writes only produce the
  current version, and a newer version is read best-effort instead of discarded — a rolling upgrade or
  a rollback loses nothing. See [docs/REDIS-MIGRATION.md](docs/REDIS-MIGRATION.md).
- The album due sorted set now expires (`EXPIRE 3600`) instead of living forever, so an abandoned
  media group cannot leave a permanent member behind.

### Transport selection

- **`CnetOptions.Transport`** (`CnetTransport.TelegramBot` by default, `CnetTransport.CnetEngine`
  optional) chooses the client at the DI seam. `UseCnetTransport()` sets it and registers
  `ICnetEngineClientFactory`; asking for the engine without that package throws at startup with the
  instruction rather than at the first update. The core package still has no reference to the engine.

### Adapter completeness

- **The adapter now carries every documented method.** 35 explicit mappings plus a raw path: the
  request is serialised with Telegram.Bot's own options, posted through the engine's
  `SendRawAsync`, and the result bound back to the caller's type.
- **A 429 on the engine path is retried by the runtime's policy**: the translated
  `ApiRequestException` carries `retry_after`, so `RetryExecutor` backs off and resends instead of the
  error escaping the transport (`A429OnTheEngineUsesTheRuntimeRetryPolicy`).
- `BotClient.SendRawAsync(method, JsonElement)` is public, so a caller holding Bot API parameters this
  engine has not modelled yet is never blocked.
- A request that carries a local file is **refused** on the raw path (`CarriesUpload` walks the object
  graph), because a serialised upload would silently arrive without its bytes.

### Typed coverage

- **442 of 442 documented types modelled.** `schema/models.py` generates 416 model classes from the
  snapshot and `schema/mapping.py` is the single place that maps a documented type to C#; every
  generated parameter and every generated result is typed. Four generated fields remain `JsonElement`
  — the rich-message `cells`/`media`/`photos` fields whose documented type allows several shapes —
  and `SchemaTypingTests.OnlyDocumentedUnionsStayJsonElement` pins them by name.
- Fields the reference types as `True` are `bool?`, and a parameter the reference marks required is
  required in C# (no default, non-nullable): 252 generated parameters now fail the build when omitted
  instead of failing at Telegram.
- `BotMessage`, `BotChat` and `BotUser` model the 27 documented flags they were dropping — `is_forum`,
  `is_topic_message`, `has_protected_content`, `is_premium`, the `*_chat_created` service messages and
  the rest — so routing decisions no longer need the raw payload.
- Per-method fixtures are synthesised from the type schema (`schema/fixtures.py`), so all 194 methods
  are still exercised against a valid, documented response shape.
- Native AOT re-verified with the full model set: zero trim/AOT warnings, 9.8 MB binary,
  `aot-ok gifts=0 poll=7 commands=0`.

### Every documented shape, on both sides

- All **29 documented update kinds** are mapped: `inline_query`, `message_reaction`, `my_chat_member`,
  `poll`, `chat_boost`, the business-account kinds and the rest no longer arrive as an empty update or
  a skipped one. A guard test fails if the reference grows a kind the adapter does not build.
- `chat_id` is the documented `Integer or String` union: `BotChatId` sends a number for an id and a
  string for `@channelusername`, in all 99 documented parameters and the four model fields.
- Every file-taking method uploads bytes: `sendVideoNote`, `sendLivePhoto` (both files in one
  request), `setChatPhoto`, `setStickerSetThumbnail`, `uploadStickerFile` and the `certificate` of
  `setWebhook`, plus `SendMediaGroupAsync` for albums whose items are streams (`attach://file<n>`).
  Nothing is refused for carrying a local file any more.
- `InputFile` maps to a reference string in the models, so a record no longer pretends a file is an
  empty object.
- `IUpdateChannel.ReportsAttempts` says whether a channel counts deliveries itself; the processor warns
  once at startup when the attempt cap can only be per process.

### Updates that cannot be mapped, and updates that keep failing

- `TelegramBotAdapter.UnmappedUpdates` makes the polling path explicit: `Skip` logs the kind and
  delivers the rest of the poll (`UseCnetTransport()` selects it), `Throw` fails the poll with the kind
  named (the default for a directly constructed adapter). `channel_post` and `edited_channel_post` are
  now mapped, so a channel bot no longer receives an empty update.
- The webhook path is unchanged and mapper-free: it deserialises every documented kind into
  Telegram.Bot's model, which `AdapterUpdateMappingTests` now proves per path.
- `CnetOptions.MaxUpdateAttempts` (default 5) bounds `RetryFailedLeasedUpdates`, and an
  `IDeadLetterSink` receives the update that reached the cap. Before this, a permanently failing
  leased update was redelivered forever with no end.
- The dead-letter handoff is **fail-closed**: the lease is acknowledged only after the sink accepted the
  update. A missing sink or a throwing sink leaves the update in the queue and logs an error, so the
  bounded retry never turns into silent data loss — the price is that bounded retry needs a working
  sink.
- Attempt counts live in Redis (`<KeyPrefix>:attempt:<entryId>`, 24 h lifetime, deleted on
  acknowledgement), so the cap holds across restarts and replicas instead of resetting with the
  process.
- `IUnmappedUpdateSink` receives an update the polling path skips, with its documented kind, so
  `UnmappedUpdateKind.Skip` no longer ends the payload's life at a log line. A sink that throws fails
  the poll instead of dropping the update, and `FileUnmappedUpdateSink` is the built-in JSONL
  implementation for callers that want retention without writing one.
- The adapter learns `BotId` from `getMe` and applies `Timeout` to polling as a deadline; the two
  request/response events remain unsupported and are documented as such.

### Performance

- Endpoint URIs are built once per method instead of parsed per call, and response bodies are read
  through an `ArrayPool` buffer sized from `Content-Length`. Re-measured against Telegram.Bot 22.10.5.2
  on 2026-12-21 with the same fixtures: `getMe` 0.79 → 0.70 µs, `sendMessage` 1.23 → 1.09 µs,
  `getUpdates` 1.89 → 1.78 µs, allocation −23…−41% per call; parsing an update is 17% slower but
  allocates 23% less. Tables and method in `docs/PERFORMANCE.md`.
- On the same rig the HTTP stress run reports 50 815 and 50 957 updates/s on the engine against
  38 848 and 47 114 on Telegram.Bot, with p99 78.6 ms against 122.2 ms. Two runs per mode; the gap is
  a direction on one machine, not a promise.
- Serialising requests through `SerializeToUtf8Bytes` was measured and reverted: it allocates 0.45 KB
  more per send than `JsonContent`.

### Notes

- The adapter refuses an option the engine does not model (`entities`, `message_effect_id`,
  `protect_content`, `business_connection_id`, `rich_message`, stream uploads) with the field name
  instead of sending a request that loses it.
- 227 tests, zero build warnings, zero skipped; the Redis suite ran against a live `redis-server`.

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

### Schema

- **`schema/telegram-bot-api-10.5.json`** — the Bot API 10.5 reference as data: 194 methods, 997
  parameters, 442 types and 1 992 fields, extracted by `schema/extract.py` (which has a `--check` mode
  against the live docs). The target surface is now counted from Telegram's reference rather than
  from another library's assembly, which is why the old "206 methods / 507 types" numbers were
  replaced.
- **Three guards** (`SchemaCoverageTests`): every engine method is documented, every serialised
  request field is a documented parameter, every modelled field is a documented field.
- **`schema/gen.py`** — renders a request record from the snapshot and verifies the handwritten ones
  (`--check-covered`: 8 of 8 match); parameters whose type has no agreed mapping are reported, not
  guessed.

### Every documented shape, on both sides

- All **29 documented update kinds** are mapped: `inline_query`, `message_reaction`, `my_chat_member`,
  `poll`, `chat_boost`, the business-account kinds and the rest no longer arrive as an empty update or
  a skipped one. A guard test fails if the reference grows a kind the adapter does not build.
- `chat_id` is the documented `Integer or String` union: `BotChatId` sends a number for an id and a
  string for `@channelusername`, in all 99 documented parameters and the four model fields.
- Every file-taking method uploads bytes: `sendVideoNote`, `sendLivePhoto` (both files in one
  request), `setChatPhoto`, `setStickerSetThumbnail`, `uploadStickerFile` and the `certificate` of
  `setWebhook`, plus `SendMediaGroupAsync` for albums whose items are streams (`attach://file<n>`).
  Nothing is refused for carrying a local file any more.
- `InputFile` maps to a reference string in the models, so a record no longer pretends a file is an
  empty object.
- `IUpdateChannel.ReportsAttempts` says whether a channel counts deliveries itself; the processor warns
  once at startup when the attempt cap can only be per process.

### Updates that cannot be mapped, and updates that keep failing

- `TelegramBotAdapter.UnmappedUpdates` makes the polling path explicit: `Skip` logs the kind and
  delivers the rest of the poll (`UseCnetTransport()` selects it), `Throw` fails the poll with the kind
  named (the default for a directly constructed adapter). `channel_post` and `edited_channel_post` are
  now mapped, so a channel bot no longer receives an empty update.
- The webhook path is unchanged and mapper-free: it deserialises every documented kind into
  Telegram.Bot's model, which `AdapterUpdateMappingTests` now proves per path.
- `CnetOptions.MaxUpdateAttempts` (default 5) bounds `RetryFailedLeasedUpdates`, and an
  `IDeadLetterSink` receives the update that reached the cap. Before this, a permanently failing
  leased update was redelivered forever with no end.
- The dead-letter handoff is **fail-closed**: the lease is acknowledged only after the sink accepted the
  update. A missing sink or a throwing sink leaves the update in the queue and logs an error, so the
  bounded retry never turns into silent data loss — the price is that bounded retry needs a working
  sink.
- Attempt counts live in Redis (`<KeyPrefix>:attempt:<entryId>`, 24 h lifetime, deleted on
  acknowledgement), so the cap holds across restarts and replicas instead of resetting with the
  process.
- `IUnmappedUpdateSink` receives an update the polling path skips, with its documented kind, so
  `UnmappedUpdateKind.Skip` no longer ends the payload's life at a log line. A sink that throws fails
  the poll instead of dropping the update, and `FileUnmappedUpdateSink` is the built-in JSONL
  implementation for callers that want retention without writing one.
- The adapter learns `BotId` from `getMe` and applies `Timeout` to polling as a deadline; the two
  request/response events remain unsupported and are documented as such.

### Performance

- Endpoint URIs are built once per method instead of parsed per call, and response bodies are read
  through an `ArrayPool` buffer sized from `Content-Length`. Re-measured against Telegram.Bot 22.10.5.2
  on 2026-12-21 with the same fixtures: `getMe` 0.79 → 0.70 µs, `sendMessage` 1.23 → 1.09 µs,
  `getUpdates` 1.89 → 1.78 µs, allocation −23…−41% per call; parsing an update is 17% slower but
  allocates 23% less. Tables and method in `docs/PERFORMANCE.md`.
- On the same rig the HTTP stress run reports 50 815 and 50 957 updates/s on the engine against
  38 848 and 47 114 on Telegram.Bot, with p99 78.6 ms against 122.2 ms. Two runs per mode; the gap is
  a direction on one machine, not a promise.
- Serialising requests through `SerializeToUtf8Bytes` was measured and reverted: it allocates 0.45 KB
  more per send than `JsonContent`.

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
