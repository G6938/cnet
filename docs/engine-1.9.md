# The cnet engine, 1.9

Status: design contract for the client cnet runs on. Companion to
[INDEPENDENT_API_DESIGN.md](INDEPENDENT_API_DESIGN.md), which sets the programme; this file fixes
the shape of the engine itself so it can be built and measured.

## Decision that has to come first

`Cnet.BotApi` today owns both a transport *and* its own models (`BotUpdate`, `BotMessage`,
`BotUser`, …). cnet's runtime owns Telegram.Bot's models. There are three ways to land this in 1.9,
and they are not equivalent:

| | 1.9 behaviour | Cost |
|---|---|---|
| **A. Engine standalone (recommended)** | `cnet.botapi` + `cnet.compiler` ship as usable packages; the cnet runtime keeps Telegram.Bot until 2.0 | members migrate in 2.0; two model sets coexist for one release |
| **B. Engine under cnet, via converters** | cnet's public API unchanged, transport replaced | every update is parsed twice and every send converted: the engine's speed win is spent on conversion |
| **C. Engine under cnet, own models** | one model set, fastest | this is 2.0: every handler signature changes |

A is recommended: it ships a fast, AOT-clean client in a minor release, keeps `main` source
compatible, and does not write converters that get deleted in 2.0. B looks attractive but pays the
engine's advantage back on every message.

## The engine's layers

```mermaid
flowchart TB
  subgraph catalogue["Request catalogue (generated)"]
    R["IBotRequest&lt;TResponse&gt;<br/>MethodName · WriteParameters(Utf8JsonWriter)"]
  end
  subgraph engine["Engine"]
    T["IBotTransport.SendAsync"]
    P["Retry policy (one layer)"]
    H["HttpClient + SocketsHttpHandler"]
    F["Streaming files / multipart"]
    L["Long-poll loop"]
  end
  subgraph json["JSON"]
    C1["Updates context"]
    C2["Messages context"]
    C3["…one context per family"]
  end
  R --> T --> P --> H
  T --> F
  L --> T
  C1 --> T
```

### Transport contract

Four members, because that is the whole surface the Bot API needs — Telegram.Bot's
`ITelegramBotClient` is exactly `SendRequest<T>`, two `DownloadFile` overloads and `TestApi`:

```csharp
public interface IBotTransport
{
    ValueTask<TResponse> SendAsync<TResponse>(IBotRequest<TResponse> request, CancellationToken cancellationToken);
    ValueTask DownloadAsync(string filePath, Stream destination, CancellationToken cancellationToken);
    ValueTask<TResponse> UploadAsync<TResponse>(IBotRequest<TResponse> request, Stream content, string fileName, …);
    bool SupportsLocalServer { get; }
}
```

`IBotRequest<TResponse>` writes its own parameters (`Utf8JsonWriter` or `MultipartFormDataContent`)
so the engine never builds an intermediate DTO. Responses deserialize through the family context,
never reflection.

### Retry policy: one layer, keyed on idempotency

| Request shape | 429 | Connection failure before the request was written | Timeout or failure after the write |
|---|---|---|---|
| Idempotent (`getMe`, `getUpdates`, `getChat`, `edit*`, `delete*`, `answer*`, `set*`) | retry, honour `retry_after` | retry with jitter | retry, bounded |
| Non-idempotent (`send*`, `copy*`, `forward*`) | retry, honour `retry_after` | retry with jitter | **do not retry** — the message may already exist |

This is the same rule already enforced in the runtime: one policy, and a rate-limited send costs
`MaxSendAttempts` requests, not their product (measured: 9 → 3).

### HTTP settings, fixed

`SocketsHttpHandler` with `PooledConnectionLifetime = 2 min`, `AutomaticDecompression = All`,
`MaxConnectionsPerServer = 50`, `ConnectTimeout = 5 s`; `HttpClient.Timeout = InfiniteTimeSpan`,
with per-request `CancellationTokenSource.CreateLinkedTokenSource(caller, timeout)`. Cancellation and
timeout must stay distinguishable, and the bot token must be redacted from exception messages, logs
and trace tags.

### JSON settings, fixed

- One `JsonSerializerContext` **per model family** (updates, messages, chats, stickers, payments,
  rich messages). A single context with 500 `[JsonSerializable]` entries already produced a
  duplicate `hintName` build failure in this repo.
- `[JsonExtensionData]` on every polymorphic or extensible type, so a new Bot API field survives a
  round trip instead of being dropped.
- Enums as strings, `DateTime` as unix seconds — as the Bot API defines, not as convenience dictates.

## Acceptance gates (fix these before writing the engine)

1. **Golden fixtures first.** Record request bytes and response bodies from the Bot API docs and a
   loopback server for: a text update, a media group, a 429 with `retry_after`, a 400 with
   `migrate_to_chat_id`, a union payload (`ChatMember`, `ReplyMarkup`), a multipart upload and a
   file download. Every later change is diffed against these.
2. **Parity harness.** The same fixture bytes go through `TelegramBotClient` and through the engine;
   the harness asserts both produce the same model values. No parity means no migration.
3. **Budgets, measured on the same machine as `docs/PERFORMANCE.md`:**

   | Metric | Budget |
   |---|---|
   | Parse one text `Update` | ≤ 1.2 µs, ≤ 1.5 KB |
   | Send one text message (encode + build) | ≤ 400 B |
   | Rate-limited send | exactly `MaxSendAttempts` requests |
   | IL warnings from cnet assemblies under `PublishAot` | 0 |
   | Hello-bot native binary | ≤ 12 MB |
   | Cold start | ≤ 50 ms |

4. **AOT publish in CI**, not on a laptop.

## What the engine must not contain

Hand-rolled JSON parsing or writing (only `Utf8JsonWriter`/`JsonSerializer` source generation), a DI
container, retry inside the transport, reflection-based model binding, a per-call `HttpClient`, a
`Task.Run` in the receive path, or a separate serialization path for "performance".

## What is written, and in what order

The runtime does not need 206 methods to stop depending on Telegram.Bot; it needs the handful it
actually calls. That subset is the first write, and it is already covered by fixtures:

| Method | Engine | Fixture + parity |
|---|---|---|
| `getMe` | ✔ | ✔ |
| `getUpdates` | ✔ | ✔ |
| `sendMessage` | ✔ | ✔ (byte-identical body, all options) |
| `editMessageText` | ✔ | ✔ (byte-identical body, all options) |
| `sendPhoto` / `sendDocument` / `sendSticker` | ✔ | ✔ (file reference or URL) |
| `copyMessage` | ✔ | ✔ |
| `sendMediaGroup` | ✔ | ✔ (byte-identical body) |
| `editMessageReplyMarkup` | ✔ | ✔ |
| `deleteMessage` | ✔ | ✔ |
| `answerCallbackQuery` | ✔ | ✔ (byte-identical body) |
| `sendChatAction` | ✔ | ✔ (byte-identical body) |
| `setMessageReaction` | ✔ | ✔ (byte-identical body) |
| `getFile` / download | ✔ | response only |
| `setWebhook` / `deleteWebhook` | ✔ | response only |
| multipart uploads (one file) | ✔ | parameters compared with Telegram.Bot's multipart body |

That is every call `CnetClient` exposes, which is what makes `UseCnetTransport()` a complete swap for
a runtime-shaped bot rather than a demo.

Order for the rest, each step ending green:

1. ~~**Transport contract** (`IBotTransport`, `IBotRequest<TResponse>`)~~ — **shipped in `Cnet.Contracts` as `IBotTransport` (`SendRawAsync`, `DownloadFileAsync`, `SupportsLocalServer`); the per-request `IBotRequest<TResponse>` writer was not needed**, **done differently, on
   purpose.** The fake that matters is an `HttpMessageHandler`: faking at the HTTP boundary keeps
   serialization, URL building and error mapping inside the test, which is where the bugs were. A
   transport interface would have moved those out of reach. `RecordingHttpHandler` is the fake, and
   `UseCnetTransport(HttpClient)` is the swap.
2. **`Cnet.TelegramBot` adapter** — **done.** `ITelegramBotClient` implemented over the engine, every
   call `CnetClient` makes mapped, unsupported fields refused by name, and the runtime drivable on
   either transport by one builder call.
3. **Runtime switches transport** (default off), one call site at a time, `Raw` still exposed.
4. **Runtime switches models** — the 2.0 break; the adapter is then deleted.
5. **Catalogue generation** expands coverage method by method; nothing generated without a fixture.

The generator can proceed in parallel with step 1, but nothing generated ships until step 4's
consumers exist, because generated code with no fixture is a guess with a compiler's confidence.

## Version map

| Release | Content |
|---|---|
| **1.9** | engine + generator standalone (`cnet.botapi`, `cnet.compiler`); runtime untouched; single retry policy; golden fixtures and parity harness in place. Mark both new packages prerelease until the catalogue covers the target Bot API. |
| **2.0** | runtime migrates to cnet models (the breaking part), `Cnet.TelegramBot` compatibility package, Redis payloads versioned with dual-read, migration guide. |

The `Bot` prefix on names (`BotUpdate`, `BotMessage`) is deliberate: it keeps the two model sets
unambiguous while they coexist, and the compatibility package's job is to map them.
