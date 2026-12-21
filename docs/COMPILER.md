# cnet.Compiler

Install `cnet` and `cnet.Compiler` in the bot project. The compiler package runs
inside the .NET 10 SDK compiler and adds no Roslyn dependency to the bot.
Use the SDK to build, including when publishing Native AOT.

```csharp
using Cnet.DependencyInjection;
using Cnet.Routing;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddCnet(o => o.BotToken = builder.Configuration["BotToken"]!)
    .UseChatIsolation()
    .UseReplayGuard()
    .UseLazyScopes()
    .MapGeneratedCommands()
    .UsePolling();
await builder.Build().RunAsync();

internal static class Commands
{
    [BotCommand("start")]
    public static async Task Start(MessageContext ctx)
    {
        await ctx.ReplyAsync("Welcome to cnet!");
    }

    [BotCommand("echo")]
    internal static async Task Echo(CommandContext ctx)
    {
        await ctx.ReplyAsync(System.Net.WebUtility.HtmlEncode(ctx.Arguments));
    }
}
```

Call `MapGeneratedCommands()` once in the assembly containing the handlers.
It emits direct calls through `OnCommand`, so middleware, error handlers and
manual registrations still apply. The last registration for a name wins
when mixing generated and manual handlers. Use `CommandContext` to avoid the
extra conversion to `MessageContext` and access parsed arguments.

CNET001 rejects invalid names or signatures. Use 1–32 lowercase ASCII letters,
digits or underscores without a slash. Methods must be public or internal,
static, non-generic, and return Task. Put them in public or internal non-generic
types. CNET002 reports duplicate generated names in the same project.
The generator scans the current compilation only. If Telegram's BotCommand
class conflicts with attribute lookup, use `[Cnet.Routing.BotCommandAttribute("start")]`.
