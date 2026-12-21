using System.Reflection;
using System.Text.Json;
using Cnet.BotApi;

namespace Cnet.Tests;

/// <summary>
/// Calls every documented method once against its own generated fixture. A wrong endpoint, a broken
/// parameter type or a result binding that does not match the reference fails here — for all 194
/// methods, not only the ones written by hand.
/// </summary>
public sealed class EveryMethodTests
{
    private const string Token = "123456:test-token";

    [Fact]
    public void EveryDocumentedMethodHasAFixture()
    {
        using var schema = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "schema", "telegram-bot-api-10.5.json")));
        var documented = schema.RootElement.GetProperty("methods").EnumerateArray()
            .Select(method => method.GetProperty("name").GetString()!)
            .ToArray();

        var missing = documented.Where(method => !File.Exists(FixturePath(method))).ToArray();

        Assert.True(missing.Length == 0, $"{missing.Length} methods have no fixture: {string.Join(", ", missing.Take(10))}. Run schema/fixtures.py.");
    }

    [Fact]
    public async Task EveryDocumentedMethodSendsAndParsesItsFixture()
    {
        using var schema = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "schema", "telegram-bot-api-10.5.json")));
        var documented = schema.RootElement.GetProperty("methods").EnumerateArray()
            .Select(method => method.GetProperty("name").GetString()!)
            .ToArray();

        var calls = MethodsByName();
        var failures = new List<string>();

        foreach (var method in documented)
        {
            if (!calls.TryGetValue(method, out var call))
            {
                failures.Add($"{method}: no engine method");
                continue;
            }

            var handler = RecordingHttpHandler.Serving((method, $"methods/{method}.json"));
            var client = new BotClient(Token, new HttpClient(handler));

            try
            {
                var task = (Task)call.Invoke(client, Arguments(call))!;
                await task;
            }
            catch (Exception exception)
            {
                var inner = exception is TargetInvocationException { InnerException: { } cause } ? cause : exception;
                failures.Add($"{method}: {inner.GetType().Name}: {inner.Message}");
                continue;
            }

            var request = handler.Requests.SingleOrDefault();
            if (request is null)
            {
                failures.Add($"{method}: no request was sent");
            }
        }

        Assert.True(failures.Count == 0, $"{failures.Count} methods failed:\n" + string.Join("\n", failures.Take(20)));
    }

    [Fact]
    public void EveryFixtureOnDiskBelongsToADocumentedMethod()
    {
        using var schema = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "schema", "telegram-bot-api-10.5.json")));
        var documented = schema.RootElement.GetProperty("methods").EnumerateArray()
            .Select(method => method.GetProperty("name").GetString()!)
            .ToHashSet(StringComparer.Ordinal);

        var directory = Path.Combine(AppContext.BaseDirectory, "Fixtures", "methods");
        var orphans = Directory.GetFiles(directory, "*.json")
            .Select(path => Path.GetFileNameWithoutExtension(path))
            .Where(name => !documented.Contains(name))
            .ToArray();

        Assert.Empty(orphans);
    }

    private static Dictionary<string, MethodInfo> MethodsByName()
    {
        var calls = new Dictionary<string, MethodInfo>(StringComparer.Ordinal);
        foreach (var method in typeof(BotClient).GetMethods(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!method.Name.EndsWith("Async", StringComparison.Ordinal) || method.Name is "DownloadFileAsync" or "DeserializeUpdate")
            {
                continue;
            }

            // A method with a stream overload has two shapes; the fixture describes the reference
            // one, where the file is a name Telegram already holds.
            if (method.GetParameters().Any(parameter => parameter.ParameterType == typeof(Stream)))
            {
                continue;
            }

            var name = method.Name[..^"Async".Length];
            var botApiName = char.ToLowerInvariant(name[0]) + name[1..];
            calls.TryAdd(botApiName, method);
        }

        return calls;
    }

    /// <summary>
    /// A value for every parameter. Handwritten methods reject nulls for required arguments, which is
    /// the behaviour under test elsewhere, so the arguments supplied here are the simplest valid ones.
    /// </summary>
    private static object?[] Arguments(MethodInfo method)
        => [.. method.GetParameters().Select(parameter => parameter.ParameterType == typeof(CancellationToken)
            ? CancellationToken.None
            : Value(parameter.ParameterType, parameter.Name!))];

    private static object? Value(Type type, string name) => type switch
    {
        _ when type == typeof(string) => name switch
        {
            "fileId" => "AgACAgQAAxkBAAIB",
            "url" => "https://example.com/hook",
            "action" => "typing",
            "title" => "cnet title",
            "phoneNumber" => "+15550001",
            "emoji" => "👍",
            "firstName" => "Ada",
            "text" => "cnet",
            _ => "cnet",
        },
        _ when type == typeof(long[]) => new long[] { 1 },
        _ when type == typeof(int[]) => new[] { 1 },
        _ when type == typeof(IReadOnlyList<int>) => new[] { 1 },
        _ when type == typeof(BotInputMedia[]) => new[] { BotInputMedia.Photo("AgACAgQAAxkBAAIB") },
        _ when type == typeof(IReadOnlyList<BotInputMedia>) => new[]
        {
            BotInputMedia.Photo("AgACAgQAAxkBAAIB"),
            BotInputMedia.Photo("AgACAgQAAxkBAAIC"),
        },
        _ when type == typeof(BotChatPermissions) => new BotChatPermissions(),
        _ when type == typeof(BotChatAdminRights) => new BotChatAdminRights(),
        _ => null,
    };

    private static string FixturePath(string method)
        => Path.Combine(AppContext.BaseDirectory, "Fixtures", "methods", method + ".json");
}
