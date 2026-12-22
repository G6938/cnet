# cnet contracts and the Telegram adapter

Three things are pinned here: what the cnet model contracts promise, exactly which Bot API calls the
adapter can carry, and that the engine puts the same bytes on the wire as Telegram.Bot. They are
enforced by `tests/Cnet.Tests/ParityTests.cs`, `TelegramAdapterTests.cs`, `WireParityTests.cs` and
`TransportParityTests.cs` against checked-in fixtures.

## Where the contracts live

`Cnet.Contracts` is the boundary, and it depends on nothing:

| Piece | Package | What it promises |
|---|---|---|
| `IBotTransport` | `cnet.contracts` | the wire: `SendRawAsync`, `DownloadFileAsync`, `SupportsLocalServer` |
| Models (442 types) | `cnet.contracts` | every documented Bot API 10.5 shape, forward-compatible through extension data |
| `BotClient` (194 methods) | `cnet.botapi` | the typed calls, one per documented method, over that transport |
| `BotTransportApi` (152 methods) | `cnet.botapi` | the same schema-driven API laid over *any* `IBotTransport`, for callers that only hold the contract |
| Runtime (`Cnet`) | `cnet` | routing, pipeline, sessions, throttling — still written against Telegram.Bot's models |

The engine and the adapter both implement `IBotTransport`; the runtime exposes whichever transport is
selected as `IBotTransport` in the container and says so plainly when that transport does not offer
it. Migrating the runtime's own handler-facing types off Telegram.Bot is the remaining 2.0 job, and
`docs/api-coupling.md` counts it (80 public members over 18 types).

## The four contracts

`Update`, `Message`, `User` and `Chat` (with `CallbackQuery`) are modelled as the *subset cnet's
runtime actually reads*, and nothing more. The rule that makes a subset safe:

> **Every field the contract does not model is preserved verbatim in `AdditionalData`.**

That is why `BotMessage` and `BotUpdate` carry `[JsonExtensionData]`: an update that contains
`entities`, `photo`, `reply_to_message`, `message_reaction` or a Bot API feature released after this
version still round-trips unchanged. `UpdatesSurviveARoundTrip` compares the property sets of the
original and re-serialized JSON, so a dropped field fails the build rather than the bot.

| Type | Modelled | Kept in extension data |
|---|---|---|
| `BotUpdate` | `update_id`, `message`, `edited_message`, `callback_query` | every other update type (reactions, payments, chat member, …) |
| `BotMessage` | `message_id`, `date`, `chat`, `text`, `caption`, `from`, `media_group_id` | entities, media arrays, replies, forwards, forum metadata |
| `BotUser` | `id`, `is_bot`, `first_name`, `last_name`, `username`, `language_code` | premium/verification flags |
| `BotChat` | `id`, `type`, `title`, `username`, `first_name` | permissions, pinned message, photo |
| `BotCallbackQuery` | `id`, `from`, `chat_instance`, `data`, `message` | `inline_message_id`, `game_short_name` |

Escaping the subset is a deliberate act: add the property, add a fixture assertion, then extend the
mapper. There is no "just add it to the model" shortcut, because every property is a contract.

## The adapter (`Cnet.TelegramBot`, experimental)

`TelegramBotAdapter` implements `ITelegramBotClient` over the cnet engine so the runtime can be
exercised on the new transport without touching handlers. It is **not** a compatibility shim for
users: it is the seam that lets the parity harness judge whether the engine is ready for 2.0.

| Bot API method | Adapter | Notes |
|---|---|---|
| `getMe` | ✔ | result mapped to `BotFullInfo` |
| `getUpdates` | ✔ | maps `message`, `edited_message`, `callback_query`, `channel_post` and `edited_channel_post`; see "Update kinds" below for every other kind |
| `sendMessage` | ✔ | body equals Telegram.Bot's own, including `parse_mode`, `reply_markup`, `reply_parameters`, `link_preview_options` |
| `editMessageText` | ✔ | same option set |
| `sendPhoto` / `sendDocument` / `sendSticker` / `sendVideo` / `sendAudio` / `sendVoice` / `sendAnimation` | ✔ | `file_id`, http(s) URL, or a seekable stream uploaded as multipart |
| `forwardMessage` / `forwardMessages` / `copyMessages` | ✔ | bulk calls take 1–100 ids |
| `sendLocation` / `sendContact` | ✔ | |
| `editMessageCaption` | ✔ | |
| `pinChatMessage` / `unpinChatMessage` | ✔ | |
| `getChatMemberCount`, `banChatMember`, `unbanChatMember`, `restrictChatMember`, `promoteChatMember`, `leaveChat`, `setChatTitle`, `setChatDescription` | ✔ | |
| `createChatInviteLink` | ✔ | |
| `getChat` / `getChatMember` / `getChatAdministrators` | raw | mapped through the raw path (`ChatFullInfo`/`ChatMember` binding) |
| every other documented method | raw | forwarded by the raw path below |
| `copyMessage` | ✔ | returns the new message id |
| `sendMediaGroup` | ✔ | 2–10 items, referenced by `file_id` or URL |
| `editMessageReplyMarkup` | ✔ | returns the edited message |
| `deleteMessage` | ✔ | |
| `answerCallbackQuery` | ✔ | only the callback id is forwarded |
| `sendChatAction` | ✔ | enum mapped back to the API name (`upload_photo`) |
| `getFile` | ✔ | |
| `setWebhook` / `deleteWebhook` | ✔ | url only |
| `setMessageReaction` | ✔ | |
| everything else | raw | forwarded through `ForwardRawAsync` |

The one thing that still fails loudly, before a request is written, is a call that carries a local
file:

```
'uploadStickerFile' carries a local file, which the raw path cannot serialise. Add an explicit
mapping for it in TelegramBotAdapter with a fixture, the way the media sends are mapped.
```

### The raw path: why the adapter is complete

35 calls have an explicit mapping — the ones the runtime makes and the ones where the shape matters.
Everything else goes through `ForwardRawAsync`: Telegram.Bot serialises its own request with
`JsonBotAPI.Options`, the engine posts that exact JSON through `SendRawAsync`, and the result is bound
back to the type the caller expects. So **every one of the 194 documented methods works through the
adapter**, hand-mapped or not.

Two limits are enforced rather than hoped for:

- **A request that can carry a local file is refused**, not sent. `MayCarryUpload` walks the *metadata*
  Telegram.Bot's own `JsonBotSerializerContext` describes — property types, never member reflection —
  and refuses a request whose type graph reaches `InputFile`. A serialised upload would otherwise look
  like an ordinary string and the file would silently not arrive.
- **Every binding is metadata-driven.** Request bodies serialise through
  `JsonBotSerializerContext.Default.GetTypeInfo(type)`, results bind through the same context, and a
  type the context does not describe is refused by name instead of failing inside a serializer.

### What Native AOT actually reports

Measured, not assumed, with `TrimmerSingleWarn=false` on a `PublishAot` build of a program that drives
the adapter end to end:

| Scope | Result |
|---|---|
| cnet call sites (adapter, mapper, engine, contracts) | **zero** IL2026 / IL2075 / IL3050 |
| the AOT-published probe binary | runs a full round trip — `getUpdates` mapped to Telegram.Bot models, `sendMessage` written to the wire |
| Telegram.Bot's own assembly | IL2072 / IL2026 / IL3050 inside `Serialization.PolymorphicJsonConverter` and `Serialization.ReplyMarkupConverter`, surfaced as the aggregate IL2104 / IL3053 |

So the honest rule is narrower than "the adapter is AOT-supported": **cnet's own code is AOT-clean, and
whether the adapter survives a given AOT build depends on which Telegram.Bot models a call touches** —
its polymorphic converters are reflection-based. The supported path for a Native AOT deployment remains
the engine, `cnet.botapi` + `cnet.contracts`, which publishes with no warnings at all.

Sizes, for the record: `Cnet.Contracts` is 377 KB and `Cnet.BotApi` 4.2 MB of managed IL; the 5.98 MB
figure quoted in reviews is the *probe application* (IL + the trimmed .NET runtime), not the framework
footprint of a package.

`SendRawAsync(method, parameters)` is also public on the engine, so a caller holding new Bot API
parameters is never blocked by a missing wrapper.

### Update kinds: mapped, skipped, or refused

The engine parses every documented update kind into extension data; the adapter can only build the
Telegram.Bot models it maps. What happens to the rest is a policy, not an accident:

| Kind | Engine parse | Adapter, polling |
|---|---|---|
| `message`, `edited_message`, `callback_query` | typed | mapped |
| the other 26 documented kinds (`channel_post`, `inline_query`, `chosen_inline_result`, `message_reaction`, `message_reaction_count`, `poll`, `poll_answer`, `my_chat_member`, `chat_member`, `chat_join_request`, `chat_boost`, `removed_chat_boost`, `shipping_query`, `pre_checkout_query`, `purchased_paid_media`, the business-account kinds, `guest_message`, `widget_query`, `shared_widget_query`, `managed_bot`, `subscription`, `stopped_message_generation`) | extension data | mapped from the raw JSON |
| a kind this Bot API version does not document | extension data | **skipped** (sink) or refused |

`EveryDocumentedUpdateKindIsMapped` reads the snapshot and fails if a documented kind is missing from
`TelegramModelMapper.MappedKinds`, so "mapped" cannot fall behind the reference.

`TelegramBotAdapter.UnmappedUpdates` picks the behaviour:

- `UnmappedUpdateKind.Skip` — the rest of the poll is still delivered, and the skipped update is
  handed to the registered `IUnmappedUpdateSink` with its documented kind. `UseCnetTransport()` selects
  this and resolves the sink from the container.

The retention rule is the same one the dead-letter path uses: **the poll is not advanced past an update
the sink did not accept.** Three outcomes, no fourth:

| State | What happens | Result |
|---|---|---|
| sink accepts the update | it is written, the rest of the poll is delivered | retained |
| sink throws | the whole poll fails with the sink's exception, logged | the runtime re-reads the same offset and the update comes back |
| no sink registered | logged as an error naming the update and the kind; the poll fails | the runtime re-reads the same offset |

`FileUnmappedUpdateSink` is a built-in storage option; each line is the
update id, the kind and the payload exactly as Telegram sent it, so it can be replayed later:

```csharp
services.AddSingleton<IUnmappedUpdateSink>(new FileUnmappedUpdateSink("unmapped-updates.jsonl"));
```
- `UnmappedUpdateKind.Throw` (the default when the adapter is constructed directly) — the poll fails
  with `NotSupportedException` naming the kind, so a test or a migration notices immediately.

The **webhook** path never runs the mapper: `MapCnetWebhook` deserialises the request body straight
into Telegram.Bot's `Update`, so every documented kind reaches a handler there. Polling and webhook
therefore differ today, and that difference is deliberate and tested
(`AdapterUpdateMappingTests.APollDeliversTheMappedKindsAndSkipsTheRest`,
`…TheWebhookPathKeepsEveryDocumentedKind`).

## Known limits of the adapter

- Options the engine does not model are refused, not dropped. `business_connection_id`, `entities`,
  `message_effect_id`, `protect_content`, `allow_paid_broadcast`, `rich_message` and the topic /
  ephemeral / suggested-post parameters throw with the field name, because a request that silently
  loses a field is worse than a request that fails.
- Stream uploads work for every file-taking method: `sendPhoto`, `sendDocument`, `sendSticker`,
  `sendVideo`, `sendAudio`, `sendVoice`, `sendAnimation`, `sendVideoNote`, `sendLivePhoto` (both files
  in one request), `setChatPhoto`, `setStickerSetThumbnail`, `uploadStickerFile` and the `certificate`
  of `setWebhook`. The stream must be seekable, because a retried request re-reads it, and it is left
  open for the caller.
- `sendMediaGroup` accepts real files through `SendMediaGroupAsync(chatId, BotMediaUpload[])`: each
  item travels as an `attach://file<n>` part in the same request, which is the only shape Telegram
  accepts for several files at once.
- `answerCallbackQuery` forwards the callback id only; `text`, `show_alert` and the other fields are
  not carried yet.
- `restrictChatMember` is not compared byte-for-byte with Telegram.Bot: Telegram.Bot omits a permission
  set to `false`, the engine sends it, and only the explicit `false` removes a right.
- Engine errors are translated to Telegram.Bot's `ApiRequestException` (with `retry_after` and
  `migrate_to_chat_id` preserved), because the runtime's retry, 429 back-off and swallowed-answer
  paths all key on that type. Without the translation a 429 on the engine path would bypass
  `RetryExecutor` entirely.
- Mapping through Telegram.Bot's model cannot recover fields that Telegram.Bot itself dropped; only
  the engine's own parse path preserves extension data.
- Chat ids are the documented `Integer or String` union: `BotChatId` carries either a numeric id or a
  `@username`, the wire form follows the type, and the adapter forwards Telegram.Bot's own `ChatId`
  unchanged in both forms.
- `BotId` is learned from the first `getMe` the adapter makes and is `0` before that — a token does not
  carry the id. `TestApi` and the runtime's start-up call both populate it.
- `Timeout` is enforced as a deadline on **polling**: a `getUpdates` is cancelled once `Timeout` plus
  the request's own long-poll `timeout` elapses. Ordinary calls rely on the `HttpClient`'s timeout,
  because a deadline there would also cut a large upload.
- `OnMakingApiRequest` and `OnApiResponseReceived` never fire: the engine builds its own request and
  exposes no `HttpRequestMessage` to hand to Telegram.Bot's event args. Nothing in the runtime
  subscribes; a caller that does must stay on the Telegram.Bot transport.

## A failing update has an end, and it never silently disappears

`RetryFailedLeasedUpdates` leaves a failed update's lease open, so a distributed queue hands it back —
which, on its own, never stops. `MaxUpdateAttempts` (default 5) bounds that, and the acknowledgement is
**the last step, not the first**:

| State at the cap | What happens | Result |
|---|---|---|
| sink registered and the write succeeds | the sink has the update, then the lease is acknowledged | the queue drops it, the data is elsewhere |
| sink registered and the write throws | the failure is logged, the lease is **not** acknowledged | the update stays queued and is retried |
| no sink registered | logged as an error once per cap crossing, lease **not** acknowledged | the update stays queued |

So the runtime never trades an update for a quiet log line: a missing or broken sink means redelivery
continues loudly, and an operator has to fix the sink to end it. The other side of the trade is stated
plainly — **bounded retry requires a working sink**; without one the update is retried until a sink
exists.

Attempts are counted by the channel, not by the worker, so the cap holds across restarts and replicas:
`RedisUpdateChannel` increments `<KeyPrefix>:attempt:<entryId>` on every delivery, expires it after
`CnetRedisOptions.AttemptLifetime` (24 h), and deletes it when the update is acknowledged. A channel
that does not track attempts (the in-memory one) leaves `UpdateLease.Attempts` at `0`, and the
processor falls back to counting in memory — which is exact for one process and only approximate
across several.

`DeadLetterTests` covers all four paths — capped with a working sink, below the cap, no sink, throwing
sink — through a channel that redelivers unacknowledged updates the way Redis does, and
`RedisTests.ChannelCountsDeliveriesInRedisSoTheAttemptCapSurvivesARestart` proves the count survives a
new worker, that the counter's lifetime is refreshed on each delivery (`PTTL` ≈ `AttemptLifetime`), and
that the key is deleted once the update is acknowledged.

Two things the cap does not promise, stated so nobody assumes them:

- **Exactly-once dead-lettering across replicas.** `MaxUpdateAttempts` counts deliveries, and a replica
  that claims the same update after the cap has been crossed also sees `≥ MaxUpdateAttempts`. If the
  replica that crossed the cap dies before acknowledging, the next one writes the same update to the
  sink again. The sink should key on `update.Id` (and be idempotent) rather than assume one call.
- **A cap for channels that do not count.** `UpdateLease.Attempts` is `0` for an in-memory channel, so
  the processor counts in its own memory: exact in one process, approximate across several, and reset
  by a restart.

## Equality is measured, not asserted

`WireParityTests` drives Telegram.Bot's own client and the cnet engine against the same recording
handler for the same call, then compares the two request bodies with their properties sorted. That
comparison is what makes "the engine is a drop-in transport" a measurement: the first draft of the
adapter passed a hand-written test while dropping `parse_mode`, `reply_markup` and `reply_parameters`,
and the byte comparison is what caught it.

`TransportParityTests` then drives the *runtime* — command dispatch, callback answers, session state —
through both transports and compares what reaches the wire.

One spelling detail: Telegram compares `parse_mode` case-insensitively, and Telegram.Bot sends
`Html`. The adapter sends `Html` too so the bodies match byte for byte; `HTML` from an engine caller
is accepted as well.

## Running the runtime on the engine

```csharp
services.AddCnet(options => options.BotToken = token)
    .UseCnetTransport()          // Cnet.TelegramBot; wraps Cnet.BotApi in the ITelegramBotClient seam
    .OnCommand("start", context => context.ReplyAsync("hello"));
```

`UseCnetTransport(HttpClient)` takes an injected client, which is how the parity tests reach a
recording handler.

The switch lives on the options, so it can also be set from configuration:

| | Meaning |
|---|---|
| `CnetOptions.Transport = CnetTransport.TelegramBot` (default) | Telegram.Bot 22.x behind `ITelegramBotClient`; nothing changes for an existing bot |
| `CnetOptions.Transport = CnetTransport.CnetEngine` | the cnet engine behind the same seam; requires `UseCnetTransport()` |

Asking for the engine without the package throws at startup with
`… no engine transport is registered. Reference the cnet.telegrambot package and call UseCnetTransport()`
instead of failing on the first update. The core package never references the engine: the wiring goes
through `ICnetEngineClientFactory`, which `cnet.telegrambot` implements.

## Why this is the order

The runtime needs ten calls (`CnetClient`'s whole surface), not 206. Building those behind a parity harness first means the
2.0 migration is a mapping exercise over a surface that is already proven equal, instead of a
rewrite with a hopeful benchmark at the end.
