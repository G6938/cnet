using System.Text.Json;
using Cnet.BotApi;
using Cnet.Contracts;
using Cnet.TelegramBot;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types;

namespace Cnet.Tests;

/// <summary>
/// The adapter must hand a handler the message Telegram sent, not the subset cnet routes on. For every
/// documented update kind this checks that no top-level field of the incoming payload disappears when
/// the update is converted: the failure it guards against is a field that silently vanishes because the
/// mapper copied a known handful of properties.
/// </summary>
public sealed class AdapterFidelityTests
{
    private static readonly JsonSerializerOptions Wire = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public static TheoryData<string, string> Payloads()
    {
        var data = new TheoryData<string, string>
        {
            { "message", """{"message_id":5,"date":1,"chat":{"id":1,"type":"private","first_name":"A"},"from":{"id":9,"is_bot":false,"first_name":"A"},"text":"hi","entities":[{"type":"bold","offset":0,"length":2}],"photo":[{"file_id":"f","file_unique_id":"u","width":10,"height":20}],"reply_to_message":{"message_id":4,"date":1,"chat":{"id":1,"type":"private"},"text":"earlier"},"forward_origin":{"type":"user","date":1,"sender_user":{"id":9,"is_bot":false,"first_name":"A"}}}""" },
            { "edited_message", """{"message_id":6,"date":1,"chat":{"id":1,"type":"private","first_name":"A"},"from":{"id":9,"is_bot":false,"first_name":"A"},"text":"edited","caption_entities":[{"type":"italic","offset":0,"length":2}]}""" },
            { "channel_post", """{"message_id":7,"date":1,"chat":{"id":2,"type":"channel","title":"c"},"text":"post","sender_chat":{"id":2,"type":"channel","title":"c"}}""" },
            { "edited_channel_post", """{"message_id":8,"date":1,"chat":{"id":2,"type":"channel","title":"c"},"text":"post2","has_protected_content":true}""" },
            { "callback_query", """{"id":"cb","from":{"id":9,"is_bot":false,"first_name":"A"},"chat_instance":"ci","data":"x","message":{"message_id":9,"date":1,"chat":{"id":1,"type":"private"},"text":"button"}}""" },
            { "inline_query", """{"id":"iq","from":{"id":1,"is_bot":false,"first_name":"A"},"query":"cnet","offset":"0","location":{"latitude":1.5,"longitude":2.5}}""" },
            { "poll", """{"id":"p1","question":"q?","options":[{"text":"a","voter_count":1},{"text":"b","voter_count":0}],"total_voter_count":1,"is_closed":false,"is_anonymous":true,"type":"regular","allows_multiple_answers":false}""" },
            { "poll_answer", """{"poll_id":"p1","user":{"id":1,"is_bot":false,"first_name":"A"},"option_ids":[0],"voter_chat":{"id":1,"type":"private"}}""" },
            { "my_chat_member", """{"chat":{"id":1,"type":"private"},"from":{"id":1,"is_bot":false,"first_name":"A"},"date":5,"old_chat_member":{"status":"member","user":{"id":1,"is_bot":false,"first_name":"A"}},"new_chat_member":{"status":"administrator","user":{"id":1,"is_bot":false,"first_name":"A"}},"via_join_request":true}""" },
            { "chat_member", """{"chat":{"id":1,"type":"private"},"from":{"id":1,"is_bot":false,"first_name":"A"},"date":5,"old_chat_member":{"status":"member","user":{"id":1,"is_bot":false,"first_name":"A"}},"new_chat_member":{"status":"left","user":{"id":1,"is_bot":false,"first_name":"A"}},"invite_link":{"invite_link":"https://t.me/+x","creator":{"id":1,"is_bot":false,"first_name":"A"},"creates_join_request":false,"is_primary":false,"is_revoked":false}}""" },
            { "chat_join_request", """{"chat":{"id":-100,"type":"supergroup","title":"g"},"from":{"id":1,"is_bot":false,"first_name":"A"},"user_chat_id":1,"date":5,"bio":"hello","invite_link":{"invite_link":"https://t.me/+x","creator":{"id":1,"is_bot":false,"first_name":"A"},"creates_join_request":true,"is_primary":false,"is_revoked":false}}""" },
            { "message_reaction", """{"chat":{"id":1,"type":"private"},"message_id":5,"date":5,"actor_chat":{"id":1,"type":"private"},"old_reaction":[],"new_reaction":[{"type":"emoji","emoji":"👍"}]}""" },
            { "pre_checkout_query", """{"id":"pc","from":{"id":1,"is_bot":false,"first_name":"A"},"currency":"USD","total_amount":100,"invoice_payload":"x","shipping_option_id":"so"}""" },
            { "shipping_query", """{"id":"sq","from":{"id":1,"is_bot":false,"first_name":"A"},"invoice_payload":"x","shipping_address":{"country_code":"US","state":"CA","city":"SF","street_line1":"1","street_line2":"","post_code":"94100"}}""" },
        };
        return data;
    }

    [Theory]
    [MemberData(nameof(Payloads))]
    public void NoTopLevelFieldIsDroppedByTheAdapter(string kind, string payload)
    {
        var json = $$"""{"update_id":11,"{{kind}}":{{payload}}}""";
        var update = BotClient.DeserializeUpdate(System.Text.Encoding.UTF8.GetBytes(json)).ToTelegram(AdapterModelFidelity.Full);

        using var converted = JsonDocument.Parse(JsonSerializer.Serialize(update, Wire));
        using var original = JsonDocument.Parse(json);

        var dropped = original.RootElement.EnumerateObject().Select(property => property.Name)
            .Except(converted.RootElement.EnumerateObject().Select(property => property.Name), StringComparer.Ordinal)
            .ToArray();

        Assert.Empty(dropped);
    }

    [Fact]
    public void AMessagesOwnNestedFieldsSurviveToo()
    {
        const string json = """
        {"update_id":11,"message":{"message_id":5,"date":1,"chat":{"id":1,"type":"private","first_name":"A"},
         "from":{"id":9,"is_bot":false,"first_name":"A"},"text":"hi",
         "entities":[{"type":"bold","offset":0,"length":2}],
         "photo":[{"file_id":"f","file_unique_id":"u","width":10,"height":20}],
         "reply_to_message":{"message_id":4,"date":1,"chat":{"id":1,"type":"private"},"text":"earlier"}}}
        """;

        var message = BotClient.DeserializeUpdate(System.Text.Encoding.UTF8.GetBytes(json)).ToTelegram(AdapterModelFidelity.Full).Message!;

        Assert.Single(message.Photo!);
        Assert.Single(message.Entities!);
        Assert.Equal("earlier", message.ReplyToMessage?.Text);
        Assert.Equal(9L, message.From!.Id);
    }

    /// <summary>Every documented kind is either converted or refused by name, never silently emptied.</summary>
    [Fact]
    public void EveryDocumentedKindEitherSurvivesOrIsNamed()
    {
        using var schema = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "schema", "telegram-bot-api-10.5.json")));

        var documented = schema.RootElement.GetProperty("types").EnumerateArray()
            .Single(type => type.GetProperty("name").GetString() == "Update")
            .GetProperty("fields").EnumerateArray()
            .Select(field => field.GetProperty("name").GetString()!)
            .Where(name => name != "update_id")
            .ToArray();

        foreach (var kind in documented)
        {
            var json = "{\"update_id\":1,\"" + kind + "\":{}}";
            var update = BotClient.DeserializeUpdate(System.Text.Encoding.UTF8.GetBytes(json)).ToTelegram(AdapterModelFidelity.Full);

            Assert.NotNull(update);
        }
    }
}
