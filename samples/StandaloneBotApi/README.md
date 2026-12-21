# Standalone Bot API echo

Set `BOT_TOKEN` in the environment and run `dotnet run --project samples/StandaloneBotApi`.
This example uses only Cnet.BotApi and a caller-owned HttpClient. Stop it with Ctrl+C.
The identity line reports a successful getMe response, not a persistent connection.
Remove an existing webhook before using polling. Telegram allows one update delivery
mode per bot. Keep the token out of logs and source control.

The example advances the offset after processing each update. It does not persist
the offset and does not retry failures. A failed or interrupted reply may be
delivered again and may have already been accepted by Telegram. This is a minimal
example, not a durable queue. Cnet.BotApi currently implements a subset of the
Bot API and does not replace the existing cnet runtime's Telegram.Bot dependency.

## Webhooks

Configure an HTTPS endpoint using `SetWebhookAsync(url, secretToken: secret)`.
At the endpoint, verify Telegram's `X-Telegram-Bot-Api-Secret-Token` header
against the configured secret before calling `BotClient.DeserializeUpdateAsync`
on the request body. Restrict request size and return a success response only
after safely accepting the update. `GetWebhookInfoAsync` reports webhook status;
`DeleteWebhookAsync` removes the webhook before switching to polling.

## Files

`SendDocumentAsync(chatId, stream, fileName)` streams a multipart upload and
leaves the caller's stream open. Resolve an existing Telegram file with
`GetFileAsync(fileId)`, then pass its `FilePath` to `DownloadFileAsync(path,
destination)`. The caller owns the destination stream. File transfers are
limited by the server's Bot API configuration.

## Scope and operation

The client supports getMe, getUpdates, sendMessage, webhook registration and
inspection, getFile, sendDocument and streaming downloads. Models cover common
messages and callback data. Other update and message fields are retained in
`AdditionalData` as JSON; the complete Bot API is not yet strongly typed.
The client does not retry requests. In particular, a failed connection may leave
the outcome of a send unknown. The supplied HttpClient is owned by the caller;
reuse it and configure a timeout longer than the polling timeout. Bot tokens
appear in request URLs, so redact URLs from application and HTTP diagnostics.
