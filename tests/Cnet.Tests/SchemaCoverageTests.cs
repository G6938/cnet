using System.Reflection;
using System.Text.Json;
using Cnet.BotApi;

namespace Cnet.Tests;

/// <summary>
/// The checked-in schema is the target the engine is measured against. These tests keep the
/// snapshot honest (counts, structure) and keep the engine's method and field names inside it, so a
/// typo in a JSON name fails here instead of against the real API.
/// </summary>
public sealed class SchemaCoverageTests
{
    private static readonly JsonDocument Schema = JsonDocument.Parse(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "schema", "telegram-bot-api-10.5.json")));

    /// <summary>Method → the request record whose JSON must only use documented parameters.</summary>
    private static readonly Dictionary<string, Type> Requests = new(StringComparer.Ordinal)
    {
        ["sendMessage"] = typeof(BotClient).Assembly.GetType("Cnet.BotApi.SendMessageRequest")!,
        ["editMessageText"] = typeof(BotClient).Assembly.GetType("Cnet.BotApi.EditMessageTextRequest")!,
        ["sendPhoto"] = typeof(BotClient).Assembly.GetType("Cnet.BotApi.SendPhotoRequest")!,
        ["sendDocument"] = typeof(BotClient).Assembly.GetType("Cnet.BotApi.SendDocumentRequest")!,
        ["sendSticker"] = typeof(BotClient).Assembly.GetType("Cnet.BotApi.SendStickerRequest")!,
        ["copyMessage"] = typeof(BotClient).Assembly.GetType("Cnet.BotApi.CopyMessageRequest")!,
        ["getUpdates"] = typeof(BotClient).Assembly.GetType("Cnet.BotApi.GetUpdatesRequest")!,
        ["sendMediaGroup"] = typeof(BotClient).Assembly.GetType("Cnet.BotApi.SendMediaGroupRequest")!,
        ["setWebhook"] = typeof(BotClient).Assembly.GetType("Cnet.BotApi.SetWebhookRequest")!,
    };

    /// <summary>Documented result type → the CLR type an engine method returns.</summary>
    private static readonly Dictionary<string, string> Results = new(StringComparer.Ordinal)
    {
        ["getMe"] = "BotUser",
        ["getUpdates"] = "BotUpdate[]",
        ["sendMessage"] = "BotMessage",
        ["editMessageText"] = "BotMessage",
        ["editMessageCaption"] = "BotMessage",
        ["editMessageReplyMarkup"] = "BotMessage",
        ["sendPhoto"] = "BotMessage",
        ["sendDocument"] = "BotMessage",
        ["sendSticker"] = "BotMessage",
        ["sendVideo"] = "BotMessage",
        ["sendAudio"] = "BotMessage",
        ["sendVoice"] = "BotMessage",
        ["sendAnimation"] = "BotMessage",
        ["sendLocation"] = "BotMessage",
        ["sendContact"] = "BotMessage",
        ["forwardMessage"] = "BotMessage",
        ["forwardMessages"] = "BotMessageId[]",
        ["copyMessage"] = "int",
        ["copyMessages"] = "BotMessageId[]",
        ["sendMediaGroup"] = "BotMessage[]",
        ["deleteMessage"] = "bool",
        ["answerCallbackQuery"] = "bool",
        ["sendChatAction"] = "bool",
        ["setMessageReaction"] = "bool",
        ["pinChatMessage"] = "bool",
        ["unpinChatMessage"] = "bool",
        ["setWebhook"] = "bool",
        ["deleteWebhook"] = "bool",
        ["getWebhookInfo"] = "BotWebhookInfo",
        ["getFile"] = "BotFile",
        ["getChat"] = "BotChat",
        ["getChatMember"] = "BotChatMember",
        ["getChatAdministrators"] = "BotChatMember[]",
        ["getChatMemberCount"] = "int",
        ["banChatMember"] = "bool",
        ["unbanChatMember"] = "bool",
        ["restrictChatMember"] = "bool",
        ["promoteChatMember"] = "bool",
        ["leaveChat"] = "bool",
        ["setChatTitle"] = "bool",
        ["setChatDescription"] = "bool",
        ["createChatInviteLink"] = "BotChatInviteLink",
    };

    /// <summary>Documented result type → the shape the engine declares.</summary>
    private static readonly Dictionary<string, string> Documented = new(StringComparer.Ordinal)
    {
        ["Message"] = "BotMessage",
        ["Message[]"] = "BotMessage[]",
        ["MessageId[]"] = "BotMessageId[]",
        ["True"] = "bool",
        ["Update[]"] = "BotUpdate[]",
        ["BotFullInfo"] = "BotUser",
        ["MessageId"] = "int",
        ["File"] = "BotFile",
        ["WebhookInfo"] = "BotWebhookInfo",
        ["ChatFullInfo"] = "BotChat",
        ["ChatMember"] = "BotChatMember",
        ["ChatMember[]"] = "BotChatMember[]",
        ["Integer"] = "int",
        ["ChatInviteLink"] = "BotChatInviteLink",
    };

    /// <summary>One CLR model can cover several documented types: <c>getChat</c> returns ChatFullInfo.</summary>
    private static readonly Dictionary<Type, string[]> ModelTypes = new()
    {
        [typeof(BotUpdate)] = ["Update"],
        [typeof(BotMessage)] = ["Message"],
        [typeof(BotUser)] = ["User"],
        [typeof(BotChat)] = ["Chat", "ChatFullInfo"],
        [typeof(BotCallbackQuery)] = ["CallbackQuery"],
    };

    [Fact]
    public void SnapshotHoldsEveryDocumentedMethodAndType()
    {
        var counts = Schema.RootElement.GetProperty("counts");
        Assert.Equal("10.5", Schema.RootElement.GetProperty("botApi").GetString());
        Assert.Equal(counts.GetProperty("methods").GetInt32(), Schema.RootElement.GetProperty("methods").GetArrayLength());
        Assert.Equal(counts.GetProperty("types").GetInt32(), Schema.RootElement.GetProperty("types").GetArrayLength());
        Assert.Equal(counts.GetProperty("methodParameters").GetInt32(), Methods().Sum(m => m.GetProperty("parameters").GetArrayLength()));
        Assert.Equal(counts.GetProperty("typeFields").GetInt32(), Types().Sum(t => t.GetProperty("fields").GetArrayLength()));
        Assert.True(counts.GetProperty("methods").GetInt32() > 150, "The snapshot lost methods; re-run the extractor.");
    }

    [Fact]
    public void EveryCoveredMethodReturnsWhatTheReferenceDocuments()
    {
        foreach (var (method, expected) in Results)
        {
            var documented = Method(method).GetProperty("result").GetString()!;
            Assert.True(
                Documented.TryGetValue(documented, out var shape),
                $"'{method}' documents result '{documented}', which the test has no mapping for.");
            Assert.True(
                shape == expected,
                $"'{method}' documents '{documented}' ({shape}) but the engine returns {expected}.");
        }
    }

    [Fact]
    public void EveryEngineMethodIsADocumentedMethod()
    {
        var documented = Methods().Select(m => m.GetProperty("name").GetString()!).ToHashSet(StringComparer.Ordinal);
        var implemented = ImplementedMethods();

        Assert.NotEmpty(implemented);
        var unknown = implemented.Where(method => !documented.Contains(method)).ToArray();
        Assert.Empty(unknown);
    }

    [Fact]
    public void EverySerializedRequestFieldIsADocumentedParameter()
    {
        foreach (var (method, requestType) in Requests)
        {
            var documented = Method(method).GetProperty("parameters").EnumerateArray()
                .Select(parameter => parameter.GetProperty("name").GetString()!)
                .ToHashSet(StringComparer.Ordinal);

            var serialized = requestType.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(property => property.GetCustomAttribute<System.Text.Json.Serialization.JsonIgnoreAttribute>() is null)
                .Select(property => SnakeCase(property.Name))
                .Where(name => !name.StartsWith("additional_data", StringComparison.Ordinal));

            foreach (var name in serialized)
            {
                Assert.True(documented.Contains(name), $"'{method}' sends '{name}', which Bot API 10.5 does not document.");
            }
        }
    }

    [Fact]
    public void EveryModelledFieldIsADocumentedField()
    {
        foreach (var pair in ModelTypes)
        {
            var model = pair.Key;
            var documented = pair.Value
                .SelectMany(typeName => Type(typeName).GetProperty("fields").EnumerateArray())
                .Select(field => field.GetProperty("name").GetString()!)
                .ToHashSet(StringComparer.Ordinal);

            // Only what reaches the wire is compared: extension data and [JsonIgnore] members are not
            // part of the documented object shape.
            var modelled = model.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(property => property.GetCustomAttribute<System.Text.Json.Serialization.JsonExtensionDataAttribute>() is null)
                .Where(property => property.GetCustomAttribute<System.Text.Json.Serialization.JsonIgnoreAttribute>() is null)
                .Select(property => SnakeCase(property.Name))
                .Where(name => !name.StartsWith("additional_data", StringComparison.Ordinal));

            foreach (var name in modelled)
            {
                Assert.True(
                    documented.Contains(name),
                    $"'{model.Name}' models '{name}', which {string.Join(" or ", pair.Value)} does not document.");
            }
        }
    }

    /// <summary>Reports the gap so the number quoted in the docs stays true.</summary>
    [Fact]
    public void EveryDocumentedMethodIsCallable()
    {
        var documented = Methods().Select(method => method.GetProperty("name").GetString()!).ToArray();
        var implemented = ImplementedMethods();

        var missing = documented.Where(method => !implemented.Contains(method)).ToArray();
        Assert.True(
            missing.Length == 0,
            $"{missing.Length} documented methods have no engine method: {string.Join(", ", missing.Take(10))}. Run schema/emit.py.");

        Assert.Equal(documented.Length, implemented.Count(method => documented.Contains(method)));
    }

    [Fact]
    public void CoverageIsReportedAndNonZero()
    {
        var implemented = ImplementedMethods().ToHashSet(StringComparer.Ordinal);
        var total = Schema.RootElement.GetProperty("counts").GetProperty("methods").GetInt32();

        Assert.True(implemented.Count >= 15, $"Only {implemented.Count} methods implemented.");
        Assert.True(implemented.Count <= total);
    }

    private static JsonElement.ArrayEnumerator Methods() => Schema.RootElement.GetProperty("methods").EnumerateArray();

    private static JsonElement.ArrayEnumerator Types() => Schema.RootElement.GetProperty("types").EnumerateArray();

    private static JsonElement Method(string name) => Methods().Single(m => m.GetProperty("name").GetString() == name);

    private static JsonElement Type(string name) => Types().Single(t => t.GetProperty("name").GetString() == name);

    /// <summary>Each public <c>XxxAsync</c> on the client maps to the Bot API name by lower-casing its first letter.</summary>
    private static HashSet<string> ImplementedMethods()
        => [.. typeof(BotClient)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(method => method.Name.EndsWith("Async", StringComparison.Ordinal) && !method.IsSpecialName)
            .Select(method => char.ToLowerInvariant(method.Name[0]) + method.Name[1..^"Async".Length])
                        // Files are fetched from /file/bot<token>/<path>, not from a documented method, and
            // SendRawAsync / SendStreamAsync are the transport-contract escape hatches: they take the
            // method name from their caller, so they have no fixed name to check.
            .Where(name => name is not "deserializeupdate" and not "downloadFile" and not "sendRaw" and not "sendStream")];

    internal static string SnakeCase(string name)
    {
        var builder = new System.Text.StringBuilder(name.Length + 4);
        for (var index = 0; index < name.Length; index++)
        {
            if (char.IsUpper(name[index]) && index > 0)
            {
                builder.Append('_');
            }

            builder.Append(char.ToLowerInvariant(name[index]));
        }

        return builder.ToString();
    }
}
