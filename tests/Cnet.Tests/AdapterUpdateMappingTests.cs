using System.Text.Json;
using Cnet.BotApi;
using Cnet.TelegramBot;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;

namespace Cnet.Tests;

/// <summary>
/// Every update kind either reaches Telegram.Bot's model intact or is refused with the kind named.
/// The failure this guards against is silent: an update arriving as an empty object, so a handler
/// that filters on `ChannelPost` never runs and nothing looks wrong.
/// </summary>
public sealed class AdapterUpdateMappingTests
{
    private static readonly (string Kind, string Json)[] Mapped =
    [
        ("message", """{"message_id":7,"date":1,"chat":{"id":1,"type":"private"},"text":"hi"}"""),
        ("edited_message", """{"message_id":8,"date":2,"chat":{"id":1,"type":"private"},"text":"edited"}"""),
        ("channel_post", """{"message_id":9,"date":3,"chat":{"id":2,"type":"channel","title":"c"},"text":"post"}"""),
        ("edited_channel_post", """{"message_id":10,"date":4,"chat":{"id":2,"type":"channel","title":"c"},"text":"post2"}"""),
        ("inline_query", """{"id":"iq","from":{"id":1,"is_bot":false,"first_name":"A"},"query":"cnet","offset":""}"""),
        ("chosen_inline_result", """{"result_id":"r1","from":{"id":1,"is_bot":false,"first_name":"A"},"query":"cnet"}"""),
        ("poll", """{"id":"p1","question":"q?","options":[{"text":"a","voter_count":1},{"text":"b","voter_count":0}],"total_voter_count":1,"is_closed":false,"is_anonymous":true,"type":"regular","allows_multiple_answers":false}"""),
        ("poll_answer", """{"poll_id":"p1","user":{"id":1,"is_bot":false,"first_name":"A"},"option_ids":[0]}"""),
        ("chat_join_request", """{"chat":{"id":-100,"type":"supergroup","title":"g"},"from":{"id":1,"is_bot":false,"first_name":"A"},"user_chat_id":1,"date":5}"""),
        ("message_reaction", """{"chat":{"id":1,"type":"private"},"message_id":5,"date":5,"old_reaction":[],"new_reaction":[{"type":"emoji","emoji":"👍"}]}"""),
        ("message_reaction_count", """{"chat":{"id":1,"type":"private"},"message_id":5,"date":5,"reactions":[{"type":{"type":"emoji","emoji":"👍"},"total_count":1}]}"""),
        ("my_chat_member", """{"chat":{"id":1,"type":"private"},"from":{"id":1,"is_bot":false,"first_name":"A"},"date":5,"old_chat_member":{"status":"member","user":{"id":1,"is_bot":false,"first_name":"A"}},"new_chat_member":{"status":"administrator","user":{"id":1,"is_bot":false,"first_name":"A"}}}"""),
        ("chat_member", """{"chat":{"id":1,"type":"private"},"from":{"id":1,"is_bot":false,"first_name":"A"},"date":5,"old_chat_member":{"status":"member","user":{"id":1,"is_bot":false,"first_name":"A"}},"new_chat_member":{"status":"left","user":{"id":1,"is_bot":false,"first_name":"A"}}}"""),
        ("pre_checkout_query", """{"id":"pc","from":{"id":1,"is_bot":false,"first_name":"A"},"currency":"USD","total_amount":100,"invoice_payload":"x"}"""),
        ("shipping_query", """{"id":"sq","from":{"id":1,"is_bot":false,"first_name":"A"},"invoice_payload":"x","shipping_address":{"country_code":"US","state":"CA","city":"SF","street_line1":"1","street_line2":"","post_code":"94100"}}"""),
    ];

    /// <summary>
    /// A message's own arrays survive the mapping: an album part keeps its photo sizes, and inline
    /// formatting keeps its entities, so a handler that inspects either does not see an empty list.
    /// </summary>
    [Fact]
    public void AMessagesNestedArraysSurviveTheMapping()
    {
        var update = Engine("message", """
            {"message_id":6,"date":7,"chat":{"id":1,"type":"private"},
             "photo":[{"file_id":"f","file_unique_id":"u","width":10,"height":20}],
             "entities":[{"type":"bold","offset":0,"length":2}],
             "caption_entities":[{"type":"italic","offset":0,"length":2}],
             "text":"hi"}
            """).ToTelegram(AdapterModelFidelity.Full);

        Assert.Equal("f", Assert.Single(update.Message!.Photo!).FileId);
        Assert.Equal(MessageEntityType.Bold, Assert.Single(update.Message.Entities!).Type);
        Assert.Equal(MessageEntityType.Italic, Assert.Single(update.Message.CaptionEntities!).Type);
    }

    /// <summary>
    /// The reference documents 29 update kinds and the adapter builds all of them, so nothing a bot
    /// can subscribe to arrives as an empty object.
    /// </summary>
    [Fact]
    public void EveryDocumentedUpdateKindIsMapped()
    {
        using var schema = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "schema", "telegram-bot-api-10.5.json")));
        var documented = schema.RootElement.GetProperty("types").EnumerateArray()
            .Single(type => type.GetProperty("name").GetString() == "Update")
            .GetProperty("fields").EnumerateArray()
            .Select(field => field.GetProperty("name").GetString()!)
            .Where(name => name != "update_id")
            .ToArray();

        var missing = documented.Except(TelegramModelMapper.MappedKinds, StringComparer.Ordinal).ToArray();

        Assert.Equal(29, documented.Length);
        Assert.Empty(missing);
    }

    [Fact]
    public void EveryModelledKindSurvivesTheConversion()
    {
        foreach (var (kind, json) in Mapped)
        {
            var update = Engine(kind, json);

            Assert.Null(update.UnmappedKind());

            var converted = update.ToTelegram();

            Assert.Equal(update.UpdateId, converted.Id);

            switch (kind)
            {
                case "message":
                    Assert.Equal("hi", converted.Message?.Text);
                    break;
                case "edited_message":
                    Assert.Equal("edited", converted.EditedMessage?.Text);
                    break;
                case "channel_post":
                    Assert.Equal("post", converted.ChannelPost?.Text);
                    Assert.Equal(ChatType.Channel, converted.ChannelPost?.Chat.Type);
                    break;
                case "edited_channel_post":
                    Assert.Equal("post2", converted.EditedChannelPost?.Text);
                    break;
                case "inline_query":
                    Assert.Equal("cnet", converted.InlineQuery?.Query);
                    break;
                case "chosen_inline_result":
                    Assert.Equal("r1", converted.ChosenInlineResult?.ResultId);
                    break;
                case "poll":
                    Assert.Equal("q?", converted.Poll?.Question);
                    break;
                case "poll_answer":
                    Assert.Equal("p1", converted.PollAnswer?.PollId);
                    break;
                case "chat_join_request":
                    Assert.Equal(1, converted.ChatJoinRequest?.From.Id);
                    break;
                case "message_reaction":
                    Assert.Equal(5, converted.MessageReaction?.MessageId);
                    break;
                case "message_reaction_count":
                    Assert.Equal(5, converted.MessageReactionCount?.MessageId);
                    break;
                case "my_chat_member":
                    Assert.Equal(ChatMemberStatus.Administrator, converted.MyChatMember?.NewChatMember.Status);
                    break;
                case "chat_member":
                    Assert.Equal(ChatMemberStatus.Left, converted.ChatMember?.NewChatMember.Status);
                    break;
                case "pre_checkout_query":
                    Assert.Equal(100, converted.PreCheckoutQuery?.TotalAmount);
                    break;
                case "shipping_query":
                    Assert.Equal("US", converted.ShippingQuery?.ShippingAddress.CountryCode);
                    break;
            }
        }
    }

    [Fact]
    public void ACallbackQuerySurvivesTheConversion()
    {
        var update = Engine("callback_query", """{"id":"cb","from":{"id":1,"is_bot":false,"first_name":"A"},"chat_instance":"ci","data":"x"}""");

        var converted = update.ToTelegram();

        Assert.Equal("cb", converted.CallbackQuery?.Id);
        Assert.Equal("x", converted.CallbackQuery?.Data);
    }

    [Theory]
    [InlineData("brand_new_update", """{"id":"x"}""")]
    [InlineData("scheduled_gift", """{"id":"g"}""")]
    public void AnUnmappedKindIsRefusedWithItsName(string kind, string json)
    {
        var update = Engine(kind, json);

        var error = Assert.Throws<NotSupportedException>(() => update.ToTelegram());

        Assert.Contains(kind, error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The polling path is the one that converts engine updates into Telegram.Bot ones, so it is the
    /// path where a kind the mapper cannot build would cost the whole batch.
    /// </summary>
    [Fact]
    public async Task APollDeliversEveryDocumentedKindInTheBatch()
    {
        ITelegramBotClient bot = new TelegramBotAdapter(new BotClient("123:test", new HttpClient(RecordingHttpHandler
            .Serving(("getUpdates", "responses/mixed-updates.json")))))
        {
            UnmappedUpdates = UnmappedUpdateKind.Skip,
        };

        var updates = await bot.GetUpdates();

        // Nothing in the batch is skipped any more: all four kinds are documented and mapped.
        Assert.Equal([41, 42, 43, 44], Array.ConvertAll(updates, update => update.Id));
        Assert.Equal("hello", updates[0].Message?.Text);
        Assert.Equal("cnet", updates[1].InlineQuery?.Query);
        Assert.Equal(UpdateType.MessageReaction, updates[2].Type);
        Assert.Equal(UpdateType.ChannelPost, updates[3].Type);
        Assert.Equal("post", updates[3].ChannelPost?.Text);
    }

    [Fact]
    public async Task UnknownUpdatesAreNotSkippedWithoutASink()
    {
        var bot = new TelegramBotAdapter(
            new BotClient("123:test", new HttpClient(RecordingHttpHandler
                .Serving(("getUpdates", "responses/unknown-kind-updates.json")))))
        {
            UnmappedUpdates = UnmappedUpdateKind.Skip,
        };

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => bot.GetUpdates());
        Assert.Contains("IUnmappedUpdateSink", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ASkippedUpdateIsHandedToTheSinkWithItsKind()
    {
        var sink = new RecordingSink();
        var bot = new TelegramBotAdapter(
            new BotClient("123:test", new HttpClient(RecordingHttpHandler
                .Serving(("getUpdates", "responses/unknown-kind-updates.json")))),
            logger: null,
            sink)
        {
            UnmappedUpdates = UnmappedUpdateKind.Skip,
        };

        var updates = await bot.GetUpdates();

        Assert.Single(updates);
        Assert.Equal(["brand_new_update", "scheduled_gift"], sink.Kinds);
        Assert.Equal([42, 43], sink.UpdateIds);
        Assert.All(sink.Updates, update => Assert.NotNull(update.AdditionalData));
    }

    private sealed class RecordingSink : IUnmappedUpdateSink
    {
        public List<BotUpdate> Updates { get; } = [];

        public List<string> Kinds { get; } = [];

        public List<int> UpdateIds { get; } = [];

        public ValueTask WriteAsync(BotUpdate update, string kind, CancellationToken cancellationToken = default)
        {
            Updates.Add(update);
            Kinds.Add(kind);
            UpdateIds.Add(update.UpdateId);
            return ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task APollIsRefusedWhenTheSinkCannotKeepTheSkippedUpdate()
    {
        var bot = new TelegramBotAdapter(
            new BotClient("123:test", new HttpClient(RecordingHttpHandler
                .Serving(("getUpdates", "responses/unknown-kind-updates.json")))),
            logger: null,
            new ThrowingSink())
        {
            UnmappedUpdates = UnmappedUpdateKind.Skip,
        };

        // Failing the poll is what protects the update: the runtime re-reads the same offset, so the
        // update is delivered again instead of being advanced past and lost.
        await Assert.ThrowsAsync<InvalidOperationException>(() => bot.GetUpdates());
    }

    [Fact]
    public async Task TheFileSinkKeepsTheSkippedPayloadForReplay()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cnet-unmapped-{Guid.NewGuid():N}.jsonl");
        try
        {
            using (var sink = new FileUnmappedUpdateSink(path))
            {
                var bot = new TelegramBotAdapter(
                    new BotClient("123:test", new HttpClient(RecordingHttpHandler
                        .Serving(("getUpdates", "responses/unknown-kind-updates.json")))),
                    logger: null,
                    sink)
                {
                    UnmappedUpdates = UnmappedUpdateKind.Skip,
                };

                Assert.Single(await bot.GetUpdates());
            }

            var lines = await File.ReadAllLinesAsync(path);
            Assert.Equal(2, lines.Length);

            using var first = JsonDocument.Parse(lines[0]);
            Assert.Equal(42, first.RootElement.GetProperty("update_id").GetInt32());
            Assert.Equal("brand_new_update", first.RootElement.GetProperty("kind").GetString());
            Assert.Equal("x", first.RootElement.GetProperty("payload").GetProperty("id").GetString());

            using var second = JsonDocument.Parse(lines[1]);
            Assert.Equal("scheduled_gift", second.RootElement.GetProperty("kind").GetString());
            Assert.Equal("g", second.RootElement.GetProperty("payload").GetProperty("id").GetString());
        }
        finally
        {
            File.Delete(path);
        }
    }

    private sealed class ThrowingSink : IUnmappedUpdateSink
    {
        public ValueTask WriteAsync(BotUpdate update, string kind, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("sink is down");
    }

    [Fact]
    public async Task APollRefusesTheBatchWhenThePolicyIsToThrow()
    {
        ITelegramBotClient bot = new TelegramBotAdapter(new BotClient("123:test", new HttpClient(RecordingHttpHandler
            .Serving(("getUpdates", "responses/unknown-kind-updates.json")))));

        var error = await Assert.ThrowsAsync<NotSupportedException>(() => bot.GetUpdates());

        Assert.Contains("brand_new_update", error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The webhook path never runs the mapper: the runtime deserialises every documented kind straight
    /// into Telegram.Bot's model, so a kind the engine does not model still reaches a handler.
    /// </summary>
    [Fact]
    public void TheWebhookPathKeepsEveryDocumentedKind()
    {
        var json = """
            {"update_id":42,"inline_query":{"id":"iq-1","from":{"id":1,"is_bot":false,"first_name":"A"},"query":"cnet","offset":""}}
            """;

        var update = JsonSerializer.Deserialize(json, Telegram.Bot.JsonBotSerializerContext.Default.Update);

        Assert.NotNull(update);
        Assert.Equal(UpdateType.InlineQuery, update!.Type);
        Assert.Equal("cnet", update.InlineQuery?.Query);
    }

    /// <summary>Parses an update the way the engine does, so the extension data holds the raw kind.</summary>
    private static BotUpdate Engine(string kind, string payload)
    {
        var json = $$"""{"update_id":1,"{{kind}}":{{payload}}}""";
        var update = BotClient.DeserializeUpdate(System.Text.Encoding.UTF8.GetBytes(json));

        // message, edited_message and callback_query are modelled; everything else must survive in
        // extension data, otherwise the update would already be lost before the adapter runs.
        if (kind is not ("message" or "edited_message" or "callback_query"))
        {
            Assert.NotNull(update.AdditionalData);
            Assert.True(update.AdditionalData!.ContainsKey(kind), $"'{kind}' was not kept in extension data.");
        }

        return update;
    }
}
