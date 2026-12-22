using System.Reflection;
using System.Text.Json;
using Cnet.BotApi;

namespace Cnet.Tests;

/// <summary>
/// The type mapping is only as good as what it actually emits. These tests hold the generated
/// models and methods to the reference: the <c>True</c> pseudo-type binds as a boolean, a field the
/// reference marks required cannot be omitted at compile time, and the handful of fields that stay
/// <see cref="JsonElement"/> are the genuine unions the engine has no model for.
/// </summary>
public sealed class SchemaTypingTests
{
    private static readonly JsonDocument Schema = JsonDocument.Parse(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "schema", "telegram-bot-api-10.5.json")));

    private static readonly Assembly Engine = typeof(BotClient).Assembly;

    /// <summary>Models live in the contract assembly; the engine holds the methods that send them.</summary>
    private static readonly Assembly Contracts = typeof(BotUpdate).Assembly;

    /// <summary>The engine's wire convention: snake_case names, nulls omitted.</summary>
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    /// <summary>Documented type → the handwritten model that covers it (mirrors schema/mapping.py).</summary>
    private static readonly Dictionary<string, string> Handwritten = new(StringComparer.Ordinal)
    {
        ["Message"] = "BotMessage",
        ["User"] = "BotUser",
        ["Chat"] = "BotChat",
        ["ChatFullInfo"] = "BotChat",
        ["BotFullInfo"] = "BotUser",
        ["ForceReply"] = "BotReplyMarkup",
        ["ReplyKeyboardRemove"] = "BotReplyMarkup",
    };

    /// <summary>
    /// The documented fields whose type is a bare <c>True</c>: the reference uses it for a flag that
    /// is only meaningful when present, so the only honest C# type is <c>bool</c>.
    /// </summary>
    [Fact]
    public void EveryDocumentedTrueFieldBindsAsBoolean()
    {
        var fields = TypeFields()
            .Where(field => field.DocumentedType == "True")
            .ToArray();

        Assert.Equal(95, fields.Length);

        var wrong = new List<string>();
        foreach (var field in fields)
        {
            var property = Model(field.Type).GetProperty(field.PropertyName, BindingFlags.Public | BindingFlags.Instance);
            if (property is null)
            {
                wrong.Add($"{field.Type}.{field.Name}: not modelled");
            }
            else if ((Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType) != typeof(bool))
            {
                wrong.Add($"{field.Type}.{field.Name}: {property.PropertyType.Name}");
            }
        }

        Assert.True(wrong.Count == 0, $"{wrong.Count} True-typed fields are not booleans: {string.Join(", ", wrong)}.");
    }

    /// <summary>
    /// The four fields still typed <see cref="JsonElement"/> are the references' own unions of shapes
    /// the engine has no model for; anything else appearing here is an unmodelled field, not a union.
    /// </summary>
    [Fact]
    public void OnlyDocumentedUnionsStayJsonElement()
    {
        var unmodelled = Contracts.GetTypes()
            .Where(type => type.Namespace == "Cnet.Contracts" && !type.IsNested)
            .SelectMany(type => type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            .Where(property => property.PropertyType == typeof(JsonElement?))
            .Select(property => $"{property.DeclaringType!.Name}.{property.Name}")
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            ["BotInputRichBlockTable.Cells", "BotInputRichMessageMedia.Media", "BotRichBlockTable.Cells", "BotUserProfilePhotos.Photos"],
            unmodelled);
    }

    /// <summary>
    /// A parameter the reference marks required must be non-optional in the engine, so a missing
    /// argument is a compile error instead of a 400 from Telegram at runtime.
    /// </summary>
    [Fact]
    public void EveryRequiredParameterIsRequiredInTheEngine()
    {
        var checkedParameters = 0;

        foreach (var method in Methods())
        {
            var implementation = Implementation(method.GetProperty("name").GetString()!);
            var parameters = implementation.GetParameters()
                .ToDictionary(parameter => SchemaCoverageTests.SnakeCase(parameter.Name!), StringComparer.Ordinal);

            foreach (var documented in method.GetProperty("parameters").EnumerateArray())
            {
                if (!documented.GetProperty("required").GetBoolean())
                {
                    continue;
                }

                var name = documented.GetProperty("name").GetString()!;
                Assert.True(parameters.TryGetValue(name, out var parameter), $"'chat_id'-style parameter '{name}' is missing from {implementation.Name}.");
                if (name is "chat_id" or "from_chat_id" or "business_connection_id")
                {
                    continue;
                }

                Assert.True(
                    !parameter!.IsOptional,
                    $"'{name}' is required by the reference but optional in {implementation.Name}.");
                checkedParameters++;
            }
        }

        Assert.True(checkedParameters > 200, $"Only {checkedParameters} required parameters were checked.");
    }

    /// <summary>A flag documented as <c>True</c> survives a real JSON round trip as a boolean.</summary>
    [Fact]
    public void TrueFlagRoundTripsAsBoolean()
    {
        var pattern = JsonSerializer.Deserialize<BotBackgroundTypePattern>(
            """{"type":"pattern","is_inverted":true}""",
            Options);

        Assert.NotNull(pattern);
        Assert.True(pattern!.IsInverted);

        var json = JsonSerializer.Serialize(pattern, Options);
        using var document = JsonDocument.Parse(json);
        Assert.Equal(JsonValueKind.True, document.RootElement.GetProperty("is_inverted").ValueKind);
    }

    private static IEnumerable<(string Type, string Name, string DocumentedType, string PropertyName)> TypeFields()
    {
        foreach (var type in Documented())
        {
            var typeName = type.GetProperty("name").GetString()!;
            foreach (var field in type.GetProperty("fields").EnumerateArray())
            {
                var name = field.GetProperty("name").GetString()!;
                yield return (typeName, name, field.GetProperty("type").GetString()!.Trim(), Pascal(name));
            }
        }
    }

    private static JsonElement.ArrayEnumerator Documented() => Schema.RootElement.GetProperty("types").EnumerateArray();

    private static JsonElement.ArrayEnumerator Methods() => Schema.RootElement.GetProperty("methods").EnumerateArray();

        private static Type Model(string documentedType)
    {
        if (Handwritten.TryGetValue(documentedType, out var handwritten))
        {
            return Contracts.GetType($"Cnet.Contracts.{handwritten}")
                ?? throw new InvalidOperationException($"'{documentedType}' maps to '{handwritten}', which does not exist.");
        }

        return Contracts.GetType($"Cnet.Contracts.Bot{Clean(documentedType)}")
            ?? throw new InvalidOperationException($"'{documentedType}' has no generated model.");
    }

    /// <summary>The documented method's implementing <c>XxxAsync</c> on the client.</summary>
    private static MethodInfo Implementation(string method)
        => Array.Find(Implementations, candidate => candidate.Name == char.ToUpperInvariant(method[0]) + method[1..] + "Async")
            ?? throw new InvalidOperationException($"'{method}' has no engine method.");

    private static readonly MethodInfo[] Implementations =
        typeof(BotClient).GetMethods(BindingFlags.Public | BindingFlags.Instance);

    private static string Clean(string name)
        => string.Concat(name.Split([' ', '-', '/', '.', '(', ')'], StringSplitOptions.RemoveEmptyEntries)
            .Select(Pascal));

    private static string Pascal(string name)
        => string.Concat(name.Split('_', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => char.ToUpperInvariant(part[0]) + part[1..]));
}
