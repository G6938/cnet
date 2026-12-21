# Contributing to cnet

Thanks for helping improve cnet. This guide covers the development setup,
checks, and pull request workflow.

## Quick start

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0),
then clone and build the repository:

```bash
git clone https://github.com/G6938/cnet.git
cd cnet
dotnet restore
dotnet build --configuration Release --no-restore
dotnet test --configuration Release --no-build
```

The tracked `cnet.slnx` includes the library projects, benchmarks, and tests.
Redis integration tests start a local `redis-server` when one is available and
are skipped otherwise. Install Redis to run the full integration suite; CI
installs it on Linux. No Telegram bot token is required for the test suite.

## Project layout

| Path | Purpose |
|---|---|
| `src/Cnet` | Core client, routing, middleware, sessions, and polling |
| `src/Cnet.AspNetCore` | ASP.NET Core webhook integration |
| `src/Cnet.Redis` | Redis queue, rate limiting, sessions, and albums |
| `src/Cnet.Metrics` | Metrics integration |
| `src/Cnet.Testing` | Utilities for testing bot handlers |
| `src/Cnet.Compiler` | Command handler source generator |
| `src/Cnet.BotApi` | Experimental standalone Bot API client |
| `samples/EchoBot` | Hosted bot example |
| `samples/StandaloneBotApi` | Standalone client example |
| `tests/Cnet.Tests` | Unit and integration tests |
| `benchmarks/Cnet.Benchmarks` | Performance and load benchmarks |

## How to contribute

1. Open an issue for a substantial change so maintainers can discuss the approach.
2. Fork the repository and create a branch from `main`.
3. Make the change and add tests where they provide meaningful coverage.
4. Run the checks above and any tests relevant to the change.
5. Open a focused pull request against `main` and describe the behavior and validation.

## Performance changes

Run the relevant BenchmarkDotNet scenarios in Release mode and report the
workload, environment, commands, and results. The [performance guide](docs/PERFORMANCE.md)
contains reproduction commands and explains the limits of existing measurements.
Avoid comparing runs with different workloads as if they were equivalent.

## Coding standards

- Follow `.editorconfig` and the existing public API conventions.
- Prefer asynchronous I/O and propagate cancellation where appropriate.
- Add focused regression tests for fixes and behavioral coverage for features.
- Use source-generated `[LoggerMessage]` methods for library logging and keep
  credentials and sensitive request URLs out of logs.
- Keep dependencies small and discuss significant new core dependencies in an issue.
- Explain non-obvious behavior in code comments when it helps maintainers.

The build enables .NET analyzers and treats warnings as errors for the library
projects. CI builds and tests on Linux, Windows, and macOS.

## Commit messages

Use the imperative mood and keep the subject under 72 characters. Reference
an issue in the body when applicable.

```text
Fix overflow in outbound throttle first-send path

Fixes #12.
```

Never commit a bot token, secret, or `.env` file. If a bot token is exposed,
revoke it through @BotFather immediately.

## Security issues

Do not open a public issue for a vulnerability. Follow the
[security policy](SECURITY.md) to report it privately.

## License

By contributing, you agree that your contributions are licensed under the
[MIT License](LICENSE).
