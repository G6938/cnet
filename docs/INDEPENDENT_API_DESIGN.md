# Independent Bot API design

Status: design proposal. The existing runtime still requires Telegram.Bot.

## Dependency audit

The dependency is part of the public API, not just HTTP transport. `CnetClient.Raw`
and `ExecuteAsync` expose `ITelegramBotClient`; contexts expose Telegram `Update`,
`Message`, `CallbackQuery` and markup types. Routing, polling, update channels,
albums and options use those same types. Webhook and Redis serialization use
`JsonBotSerializerContext`; Redis persists update and album JSON. `Cnet.Testing`
also implements the Telegram client interface. Replacing only the HTTP sender
would retain the transitive dependency and would not make the framework independent.

## Target boundaries

* `Cnet.BotApi` owns Bot API contracts, request serialization, response parsing,
  file transfer and an injectable `HttpClient`. It can be used without the runtime.
* `Cnet` owns routing, update processing, sessions and rate control and references
  `Cnet.BotApi`. Keep transport internal to BotApi until measurement or independent
  reuse justifies another package.
* Existing Redis, ASP.NET Core, testing and compiler packages remain optional.
* A separately distributed compatibility adapter can reference both clients. Its
  conversion semantics and unsupported values must be explicit. It cannot provide
  transparent binary or source compatibility with every existing Telegram.Bot type.

Use the platform HTTP stack and System.Text.Json source-generated metadata. Stream
multipart bodies and downloads without buffering the full file. Keep ownership and
disposal of caller-provided streams explicit. Preserve unknown JSON fields and
polymorphic variants when practical, and test required fields and union types.
Tokens belong in the request URL as required by Telegram and must be redacted from
diagnostics, exceptions, tracing and test output. Separate cancellation from timeout.
One policy owns retries. Ambiguous failures of non-idempotent methods must not be
automatically retried. Honor explicit Telegram 429 retry delays with bounded attempts.

## Incremental delivery

1. Establish golden HTTP fixtures for representative updates, errors, 429, file
   uploads, polymorphic responses, cancellation and local Bot API server URLs.
   Record baseline AOT, size, allocations and throughput without changing payloads.
2. Introduce a versioned, validated internal schema with manual corrections and a
   deterministic offline generator. Pin the source snapshot and reject missing
   types, invalid references, contradictory optionality and nondeterministic output.
   The official documentation is not assumed to be a complete machine schema.
3. Implement a standalone BotApi vertical slice, starting with getMe, getUpdates,
   sendMessage, webhook registration and streaming files. Do not claim complete
   coverage until all methods and model variants have conformance tests.
4. Benchmark identical request and response bytes against the existing client using
   the same loopback server, runtime, warmup and retry settings. Include multipart,
   throughput, tail latency, memory, AOT size and startup. Keep network round trips
   and framework routing costs separately visible.
5. Add Cnet-owned contracts and migrate runtime call sites, webhook and Redis. Treat
   this as a major-version public API change. Provide a compatibility package and
   document type mappings and migration examples. Version persisted Redis payloads
   and verify old entries remain readable during mixed-version rollout.
6. Publish only after coverage and compatibility checks, AOT publish, stress tests,
   cancellation tests and independent review. This document does not assert that a
   new client is faster or that existing applications can switch without changes.

## Delivery semantics

Single-process chat ordering cannot guarantee cross-replica FIFO or exactly-once
execution. Specify dequeue, acknowledgement, replay-guard, failure, shutdown and
redelivery semantics together. In particular, define what happens when side effects
succeed but acknowledgement fails. Use durable partition ownership if distributed
ordering becomes a requirement; do not imply that a per-process lock provides it.
