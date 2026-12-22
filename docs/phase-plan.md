# Phase 5/6 gap: what "own models + schema generator" actually covers

Measured against the checked-in Bot API 10.5 snapshot from core.telegram.org (`schema/telegram-bot-api-10.5.json`, built by `schema/extract.py`).

| | Target surface | `Cnet.BotApi` today | Gap |
|---|---:|---:|---:|
| Bot API methods | **194** | 194 callable (42 handwritten, 152 generated) | 0 |
| Public model types | **442** | 442 | 0 |
| Typed parameters and results | **997 + 1 992** | 997 parameters, 1 992 fields, 4 `JsonElement` (rich-message unions only) | 0 |
| Public members pinned to Telegram.Bot in shipping packages | — | 80 (18 types) | must be re-homed |

The gap table above is the *planning* state. Since then: `Cnet.BotApi` ships a source-generated
`JsonSerializerContext`, models live in `Cnet.Contracts`, and the 194th method was generated after the
generator learned to skip handwritten `Stream` overloads. What remains is the last row — the 80 public
members still pinned to Telegram.Bot, which is the 2.0 migration in [ROADMAP.md](ROADMAP.md).

## Item 1 — schema generator and full coverage

The generator has to be driven by something authoritative, so the order is:

1. **Capture the schema.** Fetch `https://core.telegram.org/bots/api` (HTML) or
   `https://core.telegram.org/bots/api#available-methods` plus the "Available types" section, and
   check it into the repo as a pinned input with the Bot API version. A generator that reads the
   web at build time is not reproducible; a checked-in snapshot is.
2. **Model the schema, not the payload.** Two passes: an intermediate model (methods, parameters,
   required/optional, unions such as `ChatMember`, `ReplyMarkup`, `IAlbumInputMedia`) then emit C#.
3. **Emit `JsonSerializerContext` per model family**, not one giant context: one context with 500
   `[JsonSerializable]` types reproduces the duplicate-hint-name failure that already broke this
   build once.
4. **Verify by round-tripping fixtures.** Every generated type needs at least one JSON sample from
   the Telegram docs, asserted to deserialize and re-serialize; that is the only thing that stops a
   generator from confidently emitting plausible-but-wrong code.

Until step 4 exists, the generator cannot be called "done", regardless of how many types it emits.

## Item 2 — migrating cnet onto those models

### Code migration, in dependency order

| Slice | What moves | Risk |
|---|---|---|
| Models | `Update`, `Message`, `User`, `Chat`, `CallbackQuery`, keyboards, enums | handler signatures change; this is the 2.0 break |
| Transport | `ITelegramBotClient` → cnet's own client behind the existing seam | contained by `TelegramClientOptionsFactory` |
| Contexts + routing | `UpdateContext` and friends, `CnetRouter`, command/callback lookup | touches every handler |
| Polling / webhook | `PollingService`, `CnetWebhookExtensions` | JSON contract changes |
| Redis | `RedisUpdateChannel`, `RedisAlbumStore` | **live data in Redis** |
| Testing | `FakeBotClient`, `BotTestHarness` | test-only |

### Redis data migration

Two payloads are persisted today:

- **Update queue:** stream `cnet:updates`, field `u`, value
  `JsonSerializer.Serialize(update, JsonBotSerializerContext.Default.Update)`.
- **Album buffers:** list `cnet:{album}:items:<group>`, each entry a serialized `Message`; the
  `cnet:{album}:due` sorted set only holds group keys.

Sessions are already model-agnostic (`{ "State": ..., "Data": {…} }`), and the replay guard keys on
update ids, so neither needs migrating.

Plan for the two that do:

1. **Dual read, single write.** Readers try the cnet model first, then fall back to the
   `Telegram.Bot` shape; writers emit the new shape only, tagged with a schema version field
   (`"v": 2`) so the fallback is a decision rather than a `try/catch`.
2. **Drain before cutover.** Album buffers are ephemeral (5-minute TTL) and the due index is
   short-lived, so a deployment that stops old producers first drains them naturally. The update
   stream is the one that can hold a backlog: run a drain window with old writers stopped, or keep
   the fallback reader for a full release.
3. **Never rewrite history in place.** A migration job that mutates stream entries loses the
   `XACK`/`XPENDING` bookkeeping that 1.6 fixed; dual-read has no such failure mode.

## Sequencing that keeps the tree usable

Phase 5/6 must land on its own branch. While `Cnet.BotApi` was mid-write, the whole solution failed
to compile and nobody could distinguish a regression from a work-in-progress; that is not a state
`main` should ever be in. The generator (item 1) is the safest thing to build in parallel because it
depends on nothing else in the repo.
