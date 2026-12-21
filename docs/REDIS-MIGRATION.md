# Upgrading cnet's Redis keys

The 1.8 runtime stored a bare `Update` JSON in the stream field `u`, and a bare `Message` JSON per
album item. A runtime that changes its model cannot tell such a payload from a newer one, so every
value now carries a version.

## What changed

| Key | 1.8 payload | now |
|---|---|---|
| `<prefix>updates` field `u` | `{"update_id":…}` | `{"v":1,"u":{"update_id":…}}` |
| `<prefix>::{album}:items:<chat>:<group>` item | `{"message_id":…}` | `{"v":1,"m":{"message_id":…}}` |
| `<prefix>::{album}:due` | no expiry | **`EXPIRE 3600`** on every write |

`v` is the payload version; `u` and `m` name the value so a reader never has to guess which model a
document holds.

## The upgrade is dual-read, single-write

- **Reads accept both shapes.** `RedisPayloads.TryReadUpdate` unwraps an envelope and falls back to
  parsing the payload as a pre-1.8 `Update`; the same happens for album items. A 1.8 producer and a
  1.9 consumer can run side by side during a rolling deploy.
- **Writes only produce the current version.** Every newly enqueued update and every collected album
  item is rewritten in the envelope format, so old payloads drain on their own.
- **A newer version than this build understands is read best-effort**, not discarded: the fields this
  build models bind, and anything else stays in `AdditionalData`. That keeps a rollback from losing
  data queued by a newer build.

`RedisPayloads.VersionOf(payload)` returns `0` for a pre-1.8 payload, so a migration can be counted
from outside the process: anything still returning `0` is a producer that has not been upgraded.

## Cleanup you may want to do once

- The album due set now expires after an hour, so an abandoned media group no longer leaves a member
  behind forever. Sets written before this release keep their old members until they are claimed;
  `DEL <prefix>::{album}:due` is safe once every consumer is on this version.
- Nothing else needs flushing. There is no schema change to sessions, throttles or the replay guard:
  their values are opaque and scoped by key.

## What is not versioned yet

Session values (`GetAsync<T>`/`SetAsync<T>`) are serialized by the caller's own type, so the caller owns
their shape. Version them by changing the session key prefix (`CnetRedisOptions.KeyPrefix`) if a model
change would break them.
