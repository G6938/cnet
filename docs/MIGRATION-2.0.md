# 2.0 migration: the runtime gets its own models

The runtime is written against Telegram.Bot's types. [api-coupling.md](api-coupling.md) counts the
cost: **80 public members over 18 types**. This file is the order the work happens in, so each step is
reviewable on its own and the suite stays green in between.

## What already exists (2.0 prerequisites, landed)

- `cnet.contracts` — `IBotTransport` (raw send, **streaming send**, download, local-server flag) and
  the whole model set, including the hand-written `BotUpdate`/`BotMessage`/`BotChat`/`BotUser`/
  `BotCallbackQuery` shapes with extension data.
- `cnet.botapi` — the engine, 194 documented methods, plus `BotTransportApi`, the same typed API over
  any `IBotTransport`, both AOT-clean.
- `cnet.scheduling` — the schedule layer, independent of any transport.
- AOT: the independent path publishes with zero warnings on macOS arm64 and Linux arm64, and a probe
  binary runs a full round trip.

## The 18 types, and what replaces each

| Telegram.Bot type | Replacement | Members |
|---|---|---:|
| `ITelegramBotClient` | `IBotTransport` + `BotClient` | 1 |
| `Update`, `Message`, `ChatFullInfo`, `User`, `CallbackQuery` | `BotUpdate`, `BotMessage`, `BotChat`, `BotUser`, `BotCallbackQuery` | ~40 |
| `ReplyMarkup`, `InlineKeyboardMarkup`, `ReplyKeyboardMarkup` | `BotReplyMarkup`, `BotInlineKeyboardButton` | ~10 |
| `ParseMode`, `ChatAction`, `UpdateType` (enums) | `CnetParseMode`, `CnetChatAction`, `CnetUpdateType` | ~12 |
| `SendMessageRequest`, `IAlbumInputMedia`, `InputRichMessage` | engine request records; `BotInputMedia` | ~10 |
| `TGFile`, `IExceptionParser`, `ChatMember` | `BotFile`, engine `BotApiException`, `BotChatMember` | ~7 |

## Order of work

1. **Enums and small value types** (`CnetParseMode`, `CnetChatAction`, `CnetUpdateType`): additive,
   with implicit conversions from Telegram.Bot's so 1.9 code keeps compiling.
2. **Contexts** (`UpdateContext`, `MessageContext`, `CommandContext`, `CallbackContext`, `AlbumContext`)
   move to `Bot*` types. This is the step a bot author notices; keep the old properties as
   `[Obsolete]` forwarders for one release.
3. **`CnetClient`** sends through `BotClient`/`IBotTransport` instead of `ITelegramBotClient`, so its
   40+ methods return `BotMessage`/`BotUser`/`BotFile` and take `BotReplyMarkup`/`BotChatId`.
4. **Pipeline and storage**: `IUpdateChannel`, the Redis queue, the album store and the replay guard
   carry `BotUpdate` (it already has a source-generated context, so the payload work is done).
5. **Testing**: `FakeBotClient` becomes a transport implementing `IBotTransport`; `BotTestHarness`
   stays the public shape.
6. **Adapter becomes optional**: `cnet.telegrambot` still exists, now as compatibility for handlers
   typed against Telegram.Bot — it converts in the other direction, same as today.

The package dependency disappears in step 3; steps 1-2 are what make step 3 compile, and steps 4-6 are
what make it shippable.

## What must not regress

- Handler code that reads `ctx.Message.Text`, `ctx.ChatId`, `ctx.User.Id` keeps working.
- The wire bodies stay byte-identical: `WireParityTests` compares cnet against Telegram.Bot on a
  recording handler, and that test survives the migration as the guarantee.
- The queue's serialised payload keeps a version so a rolling deploy mixes 1.9 and 2.0 replicas.
