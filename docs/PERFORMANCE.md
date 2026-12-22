# Performance

## Release check on the current tree

On 2026-12-21, BenchmarkDotNet ShortRun on Apple M5, .NET 10.0.5 measured
`LazyCommandRouteOnly` at 354.6 ns and 472 B, and `LazyCommandUpdate` at
1,112.2 ns and 1,896 B. Each includes a newly created update, chat isolation,
replay protection and a fake Telegram client. Three measured iterations have
wide timing uncertainty; allocation figures describe this workload only.
Run with `--filter '*PipelineBenchmarks.LazyCommandRouteOnly*' '*PipelineBenchmarks.LazyCommandUpdate*' --job short --iterationTime 160`.
Earlier phase-one figures were 1,016 B and 2,728 B respectively, recorded in
a separate run. Later changes including replay-guard recovery mean the older
current-pipeline measurements below do not describe the current tree.

## Current pipeline measurements

The first column is the recorded phase-one run. The two current columns use
the same two guards, per-update IDs, and a recording FakeBotClient. The lazy
path uses `UseLazyScopes()`. Each entry gives mean time and allocated bytes.
The runs took place separately. ShortRun timings vary and the queue used to
record requests can occasionally grow during a measured iteration.

| Operation | Phase one | Current | Lazy scopes |
|---|---:|---:|---:|
| Command without reply, including input | 385 ns / 1,016 B | 351 ns / 472 B | 195 ns / 416 B |
| Command with reply, including input | 972 ns / 2,728 B | 936 ns / 1,896 B | 715 ns / 1,840 B |
| Command with reply, existing input | — | 904 ns / 1,640 B | 692 ns / 1,584 B |
| Resolve scope, client and pipeline | 123 ns / 408 B | 142 ns / 128 B | — |

The 512 B goal was met. Including the 256 B Update wrapper, the reply path
still exceeds the 1,700 B threshold by 140 B. Prepared inputs use a ring of
131,072 unique IDs larger than the replay guard window. The same guard runs
on every operation. This separates creation of the incoming Update from
the work a handler does once it receives one. No network calls are timed.

The pipeline cache uses router identity and the middleware enumerable returned
by DI. Singleton middleware can reuse the compiled chain. A new middleware
array creates a separate chain, so a scoped middleware instance is never
promoted to a singleton. The command shortcut is limited to built-in guards.
Text sends pass state into the retry loop without capturing delegates.

```bash
dotnet run -c Release --project benchmarks/Cnet.Benchmarks -- --filter '*PipelineBenchmarks*' --job short --iterationTime 160
```

## Direct Telegram.Bot comparison

```bash
dotnet run -c Release --project benchmarks/Cnet.Benchmarks -- --filter '*TelegramComparison*' --job short --iterationCount 8 --iterationTime 250
```

| Path | Mean | Allocated |
|---|---:|---:|
| Telegram.Bot, direct branch | 132.5 ns | 1.32 KiB |
| cnet, eager scope | 378.2 ns | 1.60 KiB |
| cnet, lazy scope | 224.0 ns | 1.55 KiB |

All three receive the same existing `/start` message and send `ok` in HTML
mode with link previews disabled through the same non-recording fake client.
The direct branch checks the text and calls Telegram.Bot. The cnet paths
resolve a registered command and return the message ID. No replay guard,
chat isolation, retries beyond the first attempt, or throttling are active.
This measures the cost of the abstraction for one simple command. It does
not compare two fully featured bots or predict Telegram network latency.

## Load test

```bash
dotnet run -c Release --project benchmarks/Cnet.Benchmarks -- --stress 1000000 8 256
dotnet run -c Release --project benchmarks/Cnet.Benchmarks -- --stress 20000 8 256 --http
dotnet run -c Release --project benchmarks/Cnet.Benchmarks -- --stress 60000 8 256 --http --engine
dotnet run -c Release --project benchmarks/Cnet.Benchmarks -- --stress 60000 8 256 --http --engine --fast
dotnet run -c Release --project benchmarks/Cnet.Benchmarks -- --stress 60000 8 256 --raw
```

The transport rows are three runs each, medians quoted, measured on 2026-12-21 at 60,000 updates:
the earlier 20,000-update rows below the table were short enough that warm-up and machine state moved
them by 2×, which is why this table was re-taken with a longer run and repeated.

| Reply transport | Updates/s (3 runs) | P50 | P95 | P99 |
|---|---:|---:|---:|---:|
| Raw floor, no framework (JSON in, JSON out) | 324k / 563k / 622k | — | — | — |
| Loopback HTTP, Telegram.Bot | 46.6k / 42.6k / 50.4k | 23–27 ms | 29–38 ms | 116–119 ms |
| Loopback HTTP, cnet engine, `Full` fidelity (default) | 46.8k / 53.4k / 46.3k | 22–26 ms | 27–33 ms | 77–82 ms |
| Loopback HTTP, cnet engine, `Fast` fidelity | 50.6k / 48.1k / 45.8k | 24–25 ms | 31–49 ms | 77–88 ms |

Three things this says, in order of confidence:

1. **The engine no longer costs throughput.** cnet's median lands inside Telegram.Bot's spread; the
   tail is the durable difference — p99 is ~80 ms against ~117 ms, roughly 30% lower.
2. **Full model fidelity is not a performance cost.** It re-reads each message's payload so `photo`,
   `entities` and replies reach a handler, and it measured within noise of the fast copy. That is why
   `AdapterModelFidelity.Full` is the default.
3. **The raw floor is ~10× the pipeline**, and that is the ceiling a framework is aiming at: one update
   costs a parse, a route, a handler await and a serialised reply. The gap is the framework doing its
   job, not overhead to remove.

`--fast` selects the lighter copy, `--raw` measures the floor, and the in-memory row from the earlier
run (451k/s) still holds as the queue-only figure.

Runs use 8 workers, 256 round-robin chats, queue capacity 1,024,
lazy scopes, chat isolation, replay protection and outbound throttling off.
Every run completed all updates with zero observed FIFO errors. The test
fails on missing replies or ordering errors. Latency starts before enqueue
and includes backpressure, dispatch and completion of the reply. The runs
include startup effects. RSS samples cover the whole process including the
load generator, timing array and any loopback server, every 4,096 sends and
at completion. The default HTTP row serialises through Telegram.Bot and the `--engine` row through
the cnet engine, each against the same Kestrel endpoint on 127.0.0.1 returning a fixed JSON reply. No public Telegram traffic, webhook
ingress, API rate limits or Redis are involved.

## Earlier parser and routing measurements

The benchmark project keeps copies of the cnet 1.7.0 parsing and routing
fragments in `benchmarks/Cnet.Benchmarks/LegacyV17.cs`. Earlier pipeline
numbers are historical and cannot be reproduced from those fragments.

## Measurement environment

| | |
|---|---|
| Machine | Apple M5, 10 cores |
| OS | macOS 27.0.1 (Darwin 27.0.0) |
| Runtime | .NET 10.0.5 (SDK 10.0.201), Arm64 RyuJIT armv8.0-a |
| Tool | BenchmarkDotNet 0.15.8, `MemoryDiagnoser`, ShortRun job (3 warmup / 3 iterations) |

The earlier matrix used ShortRun. Treat the
numbers as relative comparisons (same machine, same job), not as absolute
constants; with three iterations the time confidence intervals are wide, while
allocation figures are deterministic.

## Callback routing: linear scan → prefix trie

Longest-prefix matching used to walk every registered prefix in order, so adding
routes made every callback slower:

| Routes | 1.7 linear scan | 1.8 trie | Speedup |
|---:|---:|---:|---:|
| 10 | 33.20 ns | 37.68 ns | — |
| 100 | 157.64 ns | 40.60 ns | 3.9× |
| 1000 | 1,460.49 ns | 46.29 ns | 31.6× |

At 10 routes the trie is within a few nanoseconds of the linear scan; from 100
routes upward it wins, and its cost no longer scales with the number of
registered handlers.

`CallbackRouteTable` walks the callback data once, binary-searching a sorted edge
array per character, and remembers the deepest registered prefix it passed
through. The cost is now a function of the callback payload length, not of how
many handlers a bot registers.

The 96 B allocated on that path is the `CallbackContext` object itself; the
benchmark's legacy row only measures the scan fragment.

## Command parsing and dispatch

| Method | Mean | Allocated |
|---|---:|---:|
| `Legacy` parse + match (1.7) | 61.70 ns | 296 B |
| `SpanBased` parse + match | 40.15 ns | 184 B |
| `SpanBasedNameOnly` (resolve without materialising strings) | **6.37 ns** | **0 B** |

| Method | Routes | Mean | Allocated |
|---|---:|---:|---:|
| `LegacyCommandDispatch` (parse + dictionary lookup only) | 1000 | 57.18 ns | 264 B |
| `CommandDispatch` (full `CnetRouter.RouteAsync`) | 1000 | 65.42 ns | 176 B |

Be careful with this pair: the legacy row does less work (no `CommandContext`, no
callback check, no pipeline hand-off). The meaningful result is that a 1000-route
router costs about the same as a 10-route one (62.22 ns at 10, 64.10 ns at 100,
65.42 ns at 1000), and resolving a command name without materialising strings
allocates nothing; a message that matches no command also allocates nothing in
routing.

## Handler registration

Registering handlers one call at a time is what a user writes in `Program.cs`. It used to rebuild
the callback trie on every registration, which is quadratic:

Registrations now accumulate and are folded into one routing snapshot on the first routed update
(`CnetRouter.ApplyPendingLocked`). Measuring registration alone excludes this deferred work, so it
cannot be used as an end-to-end startup comparison. `RegisterBatch`, which the DI builder uses,
applies registrations together.

## Retry policy

A rate-limited send must cost one retry policy, not two. `Telegram.Bot` retries 429 responses
inside its transport (`TelegramBotClientOptions.RetryCount`/`RetryThreshold`), and cnet's
`RetryExecutor` retries them as well, so the defaults used to multiply: 3 × 3 = 9 HTTP requests for
a single `SendTextAsync`, with the `retry_after` wait paid more than once.

cnet now owns the policy: the transport retry is off by default (`CnetOptions.Retry429InTransport`),
which makes `MaxSendAttempts` mean what it says.

| Scenario | HTTP requests for one rate-limited send |
|---|---:|
| `Retry429InTransport = true` (1.7 behaviour) | 9 |
| Default (single layer) | **3** |

`tests/Cnet.Tests/RetryPolicyTests.cs` measures both numbers through a real `TelegramBotClient`
against a stub transport, so the claim is checked rather than described.

## Infrastructure

| Method | Mean | Allocated |
|---|---:|---:|
| `ReplayGuardRegister` | 14.83 ns | 0 B |
| `EnqueueAndDequeue` (`IUpdateSource` path, used in-process) | 43.85 ns | **0 B** |
| `EnqueueAndDequeueWithLease` (distributed channels that need acks) | 61.38 ns | 32 B |
| `ThrottleFastPath` | 40.67 ns | **0 B** |
| `ChatGateRoundTrip` (per-chat isolation) | 108.83 ns | 168 B |

The in-process queue hands updates to workers through `IUpdateSource`, so no lease
object is built for the common case. A distributed channel still returns an
`UpdateLease` because the acknowledgement is the point.

`ChatGateRoundTrip` allocates 168 B because the benchmark creates a new update per
iteration through `EnterAsync`; steady state reuses the gate for a chat that is
already active.

## Client engine versus Telegram.Bot

Same fixtures, same stub transport, same warmup: only the request writer, the model layer and the
response parser differ. Reproduce with
`dotnet run -c Release --project benchmarks/Cnet.Benchmarks -- --filter '*ClientBenchmarks*' --job short`.

Re-measured 2026-12-21 after the `True`-typed fields, the required-parameter change and the adapter
work, so the whole table describes the current tree.

| Scenario | Telegram.Bot | cnet engine | Delta |
|---|---:|---:|---:|
| `getMe` | 0.84 µs / 2.75 KB | **0.68 µs / 2.11 KB** | **−19% time, −23% alloc** |
| `sendMessage` | 1.26 µs / 4.29 KB | **1.03 µs / 2.53 KB** | **−18% time, −41% alloc** |
| `getUpdates` | 1.87 µs / 5.51 KB | **1.77 µs / 3.25 KB** | **−6% time, −41% alloc** |
| parse one update (UTF-8 bytes) | **1.07 µs** / 2.34 KB | 1.27 µs / 1.80 KB | +19% time, **−35% alloc** |
| `sendMessage` through the adapter | 1.26 µs / 4.29 KB | 1.17 µs / 4.05 KB | −7% time, −6% alloc |

Re-measured again after `BotChatId` replaced `long chat_id`, which costs a branch per send and did not
move the allocation numbers.

Read this honestly:

- **The endpoint URI was the single biggest cost, and that is history.** In the 1.8 cycle, rebuilding
  `https://api.telegram.org/bot<token>/<method>` per call and re-parsing it cost 0.6–0.7 µs and
  ~0.4 KB; caching one `Uri` per method name took `getMe` from 2.06 µs to 1.33 µs and `sendMessage`
  from 2.83 µs to 1.94 µs at the time. The table above is a later, faster run on the same machine:
  read it for the current ratio, and this bullet only for why the gap exists.
- **Reading the body through a pooled buffer instead of `DeserializeAsync`** saved another ~0.2 KB
  per call: the response is read into an `ArrayPool<byte>` buffer sized from `Content-Length` and
  parsed from a span, so the parser never grows its own stream buffer.
- **Serialising the request through `SerializeToUtf8Bytes` was measured and reverted.** It looked
  cheaper but allocated 0.45 KB more per send than `JsonContent`, because the latter reuses its
  buffer writer. The table above is what survived measurement.
- **A retained-document parse was measured and rejected.** Keeping one `JsonDocument` per message
  instead of a dictionary of unknown fields sounds cheaper, but measured 2.77 µs and 2.35 KB against
  1.31 µs and 1.84 KB for the current path, so it is not in the tree.
- **Parsing is still 19% slower than Telegram.Bot while allocating 35% less.**
  `UpdateParseBenchmarks` measured earlier, not in today's run, that capturing unknown fields costs
  **0.53 µs and 1 KB per update** (2.41 µs / 1792 B against 1.87 µs / 744 B for
  a model that drops them). That is the price of
  `[JsonExtensionData]` on `BotUpdate`/`BotMessage`, and it buys forward compatibility: an update
  from a Bot API newer than this build still round-trips unchanged.
- At Telegram's rate limits (30 messages per second per bot) this is 0.6 ms of CPU per minute for
  parsing. The trade is worth stating, not hiding, and a lossy fast mode is the next lever if a bot
  ever parses thousands of updates per second.

## Native AOT

`IsAotCompatible` is on for every package and the analyzer is clean, so trim and
AOT warnings fail the build instead of surfacing during a publish.

`cnet`, `cnet.redis` and `cnet.aspnetcore` use source-generated JSON
(`JsonBotSerializerContext` from `Telegram.Bot`, plus a `JsonSerializerContext`
for sessions), so no reflection-based serialization happens at runtime.

```bash
dotnet publish samples/EchoBot -c Release -r linux-x64 -p:PublishAot=true
```

Measured on macOS arm64:

| | |
|---|---|
| Output | single 20.6 MB native binary (`osx-arm64`), no runtime required |
| Cold start | **0.17 s** (three consecutive runs, `/usr/bin/time -p`) |
| Build time | ~40 s |

Session values in AOT builds should use the `JsonTypeInfo<T>` overloads
(`session.GetAsync("name", MyJsonContext.Default.String)`); the generic
`GetAsync<T>`/`SetAsync<T>` are annotated `[RequiresUnreferencedCode]` because
they need reflection metadata for `T`.

## Tracing

`CnetDiagnostics.ActivitySource` publishes one `Activity` per processed update
(`cnet.update`, `ActivityKind.Consumer`) with `cnet.update.id`,
`cnet.update.type` and `cnet.chat.id` tags. Register an
`ActivityListener`/OpenTelemetry tracer for source `Cnet` to collect them; with
no listener the instrumentation returns `null` and costs nothing.

## Reproducing

```bash
dotnet build -c Release
dotnet test tests/Cnet.Tests/Cnet.Tests.csproj
dotnet run -c Release --project benchmarks/Cnet.Benchmarks -- --filter '*' --job short
```

Results land in `BenchmarkDotNet.Artifacts/results/`.
