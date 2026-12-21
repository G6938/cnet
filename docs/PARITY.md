# Golden fixtures and the parity harness

The rule: **the same Bot API bytes must produce the same values through `Telegram.Bot` and through
the cnet engine.** Anything the engine reads differently is a migration blocker for 2.0, not a test
detail. `tests/Cnet.Tests/ParityTests.cs` enforces it; `tests/Cnet.Tests/Fixtures/` holds the bytes.

## Layout

```
tests/Cnet.Tests/Fixtures/
  updates/     bare Update objects (what a webhook or getUpdates yields)
  responses/   response envelopes  { "ok": true, "result": … }
  errors/      error envelopes     { "ok": false, "error_code": …, "parameters": { … } }
```

Updates are bare because both stacks deserialize an update object directly: `Telegram.Bot` through
`JsonBotAPI.Options`, cnet through `BotClient.DeserializeUpdateAsync`. Responses stay in their
envelope because that is what the transport layer parses.

## What is asserted

| Concern | Test |
|---|---|
| Update/model field parity (id, chat, text, from, date, media group, callback) | `UpdateModelsAgree` |
| Unknown update types survive | `UnknownUpdateTypesAreKeptInExtensionData` |
| Nothing is lost on re-serialization | `UpdatesSurviveARoundTrip` |
| Request body parity (`sendMessage`) | `SendMessageBodyCarriesTheSameParameters` |
| Response parity (`getMe`, `getUpdates`, `getFile`) | `GetMeResponseParsesTheSameWay`, … |
| Error mapping (429 → `retry_after`, 400 → `migrate_to_chat_id`) | `RateLimitErrorSurfacesRetryAfterOnBothClients`, `MigrationErrorSurfacesTheNewChatIdOnBothClients` |
| No dead fixtures | `EveryFixtureOnDiskIsExercised` |

`RecordingHttpHandler` serves a fixture by Bot API method name and records every request, body and
content type, so a client can be driven end to end without a network.

## What it already caught

The 400-with-`migrate_to_chat_id` fixture failed on the first run: `BotApiException` carried only
`ErrorCode`, `Description` and `RetryAfter`, so a client migrating a group to a supergroup would
have had to re-parse the description string. `MigrateToChatId` was added to the exception, and the
test now pins both clients to the same value.

## Adding a fixture

1. Drop the JSON in the right folder using the Bot API's own field names.
2. Add the method + file to `RecordingHttpHandler.Serving(...)` in the test that needs it, or parse
   the file directly for a model-level test.
3. Add the path to `EveryFixtureOnDiskIsExercised`; the test fails if a fixture exists that nothing
   reads, or if a listed fixture is missing.

## Not covered yet

- Multipart bodies byte for byte (the `sendDocument` test asserts streaming and non-disposal, not
  the exact wire bytes).
- Streaming downloads against a fixture server.
- Cancellation and timeout semantics per method.
- Any behaviour that needs a live Telegram token.

Those belong to the `sendDocument`/`download` slice of the engine, and each needs its own fixture
before the code that consumes it.
