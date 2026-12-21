using System.Net;
using System.Text;
using System.Text.Json;
using Cnet.BotApi;
using Telegram.Bot;
using Telegram.Bot.Exceptions;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;

namespace Cnet.Tests;

/// <summary>
/// The rule this file enforces: the same Bot API bytes must produce the same values through
/// Telegram.Bot and through the cnet engine. A fixture that one side reads and the other does not is
/// a migration blocker, not a test detail.
/// </summary>
public sealed class ParityTests
{
    private const string Token = "123456:test-token";

    private static readonly JsonSerializerOptions SnakeCase = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    public static TheoryData<string> UpdateFixtures => new() { "text", "media_group", "callback" };

    [Theory]
    [MemberData(nameof(UpdateFixtures))]
    public async Task UpdateModelsAgree(string fixture)
    {
        var json = Fixtures.Read($"updates/{fixture}.json");
        var telegram = ParseWithTelegram(json);
        var cnet = await ParseWithCnetAsync(json);

        Assert.Equal(telegram.Id, cnet.UpdateId);

        var telegramMessage = telegram.Message ?? telegram.CallbackQuery?.Message;
        var cnetMessage = cnet.Message ?? cnet.CallbackQuery?.Message;
        Assert.NotNull(telegramMessage);
        Assert.NotNull(cnetMessage);

        Assert.Equal(telegramMessage.Id, cnetMessage.MessageId);
        Assert.Equal(telegramMessage.Chat.Id, cnetMessage.Chat.Id);
        Assert.Equal(telegramMessage.Chat.Type.ToString(), cnetMessage.Chat.Type, ignoreCase: true);
        Assert.Equal(telegramMessage.Text, cnetMessage.Text);
        Assert.Equal(telegramMessage.From?.Id, cnetMessage.From?.Id);
        Assert.Equal(telegramMessage.From?.Username, cnetMessage.From?.Username);
        Assert.Equal(
            new DateTimeOffset(DateTime.SpecifyKind(telegramMessage.Date, DateTimeKind.Utc)).ToUnixTimeSeconds(),
            cnetMessage.Date);
        Assert.Equal(telegramMessage.MediaGroupId, cnetMessage.MediaGroupId);
        Assert.Equal(
            telegramMessage.Entities?.Length ?? 0,
            cnetMessage.AdditionalData is not null && cnetMessage.AdditionalData.ContainsKey("entities") ? 1 : 0);

        var telegramCallback = telegram.CallbackQuery;
        if (telegramCallback is not null)
        {
            Assert.NotNull(cnet.CallbackQuery);
            Assert.Equal(telegramCallback.Id, cnet.CallbackQuery.Id);
            Assert.Equal(telegramCallback.Data, cnet.CallbackQuery.Data);
            Assert.Equal(telegramCallback.From.Id, cnet.CallbackQuery.From.Id);
            Assert.Equal(telegramCallback.ChatInstance, cnet.CallbackQuery.ChatInstance);
        }
    }

    [Fact]
    public async Task UnknownUpdateTypesAreKeptInExtensionData()
    {
        var json = Fixtures.Read("updates/unknown_field.json");
        var telegram = ParseWithTelegram(json);
        var cnet = await ParseWithCnetAsync(json);

        Assert.Equal(UpdateType.MessageReaction, telegram.Type);
        Assert.NotNull(cnet.AdditionalData);
        Assert.True(cnet.AdditionalData.ContainsKey("message_reaction"));
    }

    [Fact]
    public async Task UpdatesSurviveARoundTrip()
    {
        foreach (var fixture in new[] { "text", "media_group", "callback", "unknown_field" })
        {
            var json = Fixtures.Read($"updates/{fixture}.json");
            var cnet = await ParseWithCnetAsync(json);
            var reserialized = JsonSerializer.Serialize(cnet, SnakeCase);

            using var original = JsonDocument.Parse(json);
            using var roundTripped = JsonDocument.Parse(reserialized);

            Assert.Equal(PropertyNames(original.RootElement), PropertyNames(roundTripped.RootElement));

            if (original.RootElement.TryGetProperty("message", out var originalMessage))
            {
                Assert.True(roundTripped.RootElement.TryGetProperty("message", out var roundMessage));
                Assert.Equal(PropertyNames(originalMessage), PropertyNames(roundMessage));
            }
        }
    }

    [Fact]
    public async Task GetMeResponseParsesTheSameWay()
    {
        var handler = RecordingHttpHandler.Serving(("getMe", "responses/get_me.json"));
        var telegram = await CreateTelegramClient(handler).GetMe();
        var cnet = await CreateCnetClient(handler).GetMeAsync();

        Assert.Equal(telegram.Id, cnet.Id);
        Assert.Equal(telegram.Username, cnet.Username);
        Assert.Equal(telegram.IsBot, cnet.IsBot);
        Assert.Equal(telegram.FirstName, cnet.FirstName);
        Assert.Equal(2, handler.Requests.Count);
        Assert.All(handler.Requests, request => Assert.Equal("getMe", request.Method));
    }

    [Fact]
    public async Task SendMessageBodyCarriesTheSameParameters()
    {
        var handler = RecordingHttpHandler.Serving(("sendMessage", "responses/send_message.json"));

        await CreateTelegramClient(handler).SendMessage(new ChatId(100000001L), "hello");
        var telegramBody = handler.Single("sendMessage").Body;

        var cnetMessage = await CreateCnetClient(handler).SendMessageAsync(100000001L, "hello");
        var cnetBody = handler.Requests[^1].Body;

        Assert.NotNull(telegramBody);
        Assert.NotNull(cnetBody);

        using var telegram = JsonDocument.Parse(telegramBody);
        using var cnet = JsonDocument.Parse(cnetBody);

        Assert.Equal(
            telegram.RootElement.GetProperty("chat_id").GetInt64(),
            cnet.RootElement.GetProperty("chat_id").GetInt64());
        Assert.Equal(
            telegram.RootElement.GetProperty("text").GetString(),
            cnet.RootElement.GetProperty("text").GetString());

        Assert.Equal(46, cnetMessage.MessageId);
        Assert.Equal("hello", cnetMessage.Text);
    }

    [Fact]
    public async Task GetUpdatesResponseParsesTheSameWay()
    {
        var handler = RecordingHttpHandler.Serving(("getUpdates", "responses/get_updates.json"));
        var telegram = await CreateTelegramClient(handler).GetUpdates();
        var cnet = await CreateCnetClient(handler).GetUpdatesAsync();

        Assert.Equal(telegram.Length, cnet.Length);
        Assert.Equal(2, telegram.Length);

        for (var index = 0; index < telegram.Length; index++)
        {
            Assert.Equal(telegram[index].Id, cnet[index].UpdateId);
            Assert.Equal(telegram[index].Message?.Id, cnet[index].Message?.MessageId);
            Assert.Equal(telegram[index].Message?.Chat.Id, cnet[index].Message?.Chat.Id);
            Assert.Equal(telegram[index].Message?.Text, cnet[index].Message?.Text);
            Assert.Equal(telegram[index].CallbackQuery?.Data, cnet[index].CallbackQuery?.Data);
        }
    }

    [Fact]
    public async Task GetFileResponseParsesTheSameWay()
    {
        var handler = RecordingHttpHandler.Serving(("getFile", "responses/get_file.json"));
        var telegram = await CreateTelegramClient(handler).GetFile("AgACAgQAAxkBAAI");
        var cnet = await CreateCnetClient(handler).GetFileAsync("AgACAgQAAxkBAAI");

        Assert.Equal(telegram.FileId, cnet.FileId);
        Assert.Equal(telegram.FilePath, cnet.FilePath);
        Assert.Equal(telegram.FileSize, cnet.FileSize);
    }

    [Fact]
    public async Task RateLimitErrorSurfacesRetryAfterOnBothClients()
    {
        var handler = RecordingHttpHandler.ServingWithStatus(HttpStatusCode.TooManyRequests, ("getMe", "errors/429.json"));

        var telegramError = await Assert.ThrowsAsync<ApiRequestException>(() => CreateTelegramClient(handler).GetMe());
        var cnetError = await Assert.ThrowsAsync<BotApiException>(() => CreateCnetClient(handler).GetMeAsync());

        Assert.Equal(429, telegramError.ErrorCode);
        Assert.Equal(429, cnetError.ErrorCode);
        Assert.Equal(3, telegramError.Parameters?.RetryAfter);
        Assert.Equal(3, cnetError.RetryAfter);
    }

    [Fact]
    public async Task MigrationErrorSurfacesTheNewChatIdOnBothClients()
    {
        var handler = RecordingHttpHandler.ServingWithStatus(HttpStatusCode.BadRequest, ("getMe", "errors/400_migrate.json"));

        var telegramError = await Assert.ThrowsAsync<ApiRequestException>(() => CreateTelegramClient(handler).GetMe());
        var cnetError = await Assert.ThrowsAsync<BotApiException>(() => CreateCnetClient(handler).GetMeAsync());

        Assert.Equal(400, cnetError.ErrorCode);
        Assert.Equal(-1001234567890L, telegramError.Parameters?.MigrateToChatId);
        Assert.Equal(-1001234567890L, cnetError.MigrateToChatId);
    }

    [Fact]
    public async Task EditMessageTextMatchesOnBodyAndResult()
    {
        var handler = RecordingHttpHandler.Serving(("editMessageText", "responses/edit_message.json"));

        await CreateTelegramClient(handler).EditMessageText(new ChatId(1), 46, "edited");
        var telegramBody = handler.Single("editMessageText").Body;

        var cnet = await CreateCnetClient(handler).EditMessageTextAsync(1, 46, "edited");
        var cnetBody = handler.Requests[^1].Body;

        Assert.NotNull(telegramBody);
        Assert.NotNull(cnetBody);

        using var telegram = JsonDocument.Parse(telegramBody);
        using var cnetJson = JsonDocument.Parse(cnetBody);

        Assert.Equal(
            telegram.RootElement.GetProperty("chat_id").GetInt64(),
            cnetJson.RootElement.GetProperty("chat_id").GetInt64());
        Assert.Equal(
            telegram.RootElement.GetProperty("message_id").GetInt32(),
            cnetJson.RootElement.GetProperty("message_id").GetInt32());
        Assert.Equal(
            telegram.RootElement.GetProperty("text").GetString(),
            cnetJson.RootElement.GetProperty("text").GetString());
        Assert.Equal(46, cnet.MessageId);
    }

    [Fact]
    public async Task BooleanMethodsAgreeOnEveryCall()
    {
        var cases = new (string Method, Func<TelegramBotClient, Task> Telegram, Func<BotClient, Task> Cnet)[]
        {
            ("deleteMessage",
                client => client.DeleteMessage(new ChatId(1), 46),
                client => client.DeleteMessageAsync(1, 46)),
            ("answerCallbackQuery",
                client => client.AnswerCallbackQuery("4382093857203928"),
                client => client.AnswerCallbackQueryAsync("4382093857203928")),
            ("sendChatAction",
                client => client.SendChatAction(new ChatId(1), ChatAction.Typing),
                client => client.SendChatActionAsync(1, "typing")),
            ("setMessageReaction",
                client => client.SetMessageReaction(new ChatId(1), 46, [new ReactionTypeEmoji { Emoji = "\U0001F44D" }]),
                client => client.SetMessageReactionAsync(1, 46, "\U0001F44D")),
        };

        foreach (var (method, telegramCall, cnetCall) in cases)
        {
            var handler = RecordingHttpHandler.Serving((method, "responses/true.json"));
            var telegram = CreateTelegramClient(handler);
            var cnet = CreateCnetClient(handler);

            await telegramCall(telegram);
            await cnetCall(cnet);

            Assert.Equal(2, handler.Requests.Count);
            Assert.All(handler.Requests, request => Assert.Equal(method, request.Method));
            Assert.Equal(handler.Requests[0].Body, handler.Requests[1].Body);
        }
    }

    [Fact]
    public async Task SyncAndAsyncParsersAgree()
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(Fixtures.Read("updates/text.json"));

        var fromBytes = BotClient.DeserializeUpdate(bytes);
        var fromStream = await ParseWithCnetAsync(Fixtures.Read("updates/text.json"));

        Assert.Equal(fromStream.UpdateId, fromBytes.UpdateId);
        Assert.Equal(fromStream.Message?.MessageId, fromBytes.Message?.MessageId);
        Assert.Equal(fromStream.Message?.Text, fromBytes.Message?.Text);
    }

    [Fact]
    public void EveryFixtureOnDiskIsExercised()
    {
        var expected = new[]
        {
            "errors/429.json",
            "errors/400_migrate.json",
            "responses/copy_message.json",
            "responses/copy_messages.json",
            "responses/create_chat_invite_link.json",
            "responses/edit_caption.json",
            "responses/forward_message.json",
            "responses/forward_messages.json",
            "responses/edit_message.json",
            "responses/get_chat.json",
            "responses/get_chat_administrators.json",
            "responses/get_chat_member.json",
            "responses/get_chat_member_count.json",
            "responses/get_file.json",
            "responses/get_my_star_balance.json",
            "responses/get_me.json",
            "responses/get_updates.json",
            "responses/mixed-updates.json",
            "responses/unknown-kind-updates.json",
            "responses/send_animation.json",
            "responses/send_audio.json",
            "responses/send_contact.json",
            "responses/revoke_chat_invite_link.json",
            "responses/send_dice.json",
            "responses/send_document.json",
            "responses/send_location.json",
            "responses/send_media_group.json",
            "responses/send_message.json",
            "responses/send_photo.json",
            "responses/send_poll.json",
            "responses/send_sticker.json",
            "responses/send_video.json",
            "responses/send_voice.json",
            "responses/true.json",
            "updates/callback.json",
            "updates/media_group.json",
            "updates/text.json",
            "updates/unknown_field.json",
        };

        var fixturesRoot = Path.Combine(AppContext.BaseDirectory, "Fixtures");
        // Fixtures/methods holds one response per documented method and is exercised by
        // EveryMethodTests.EveryDocumentedMethodSendsAndParsesItsFixture instead of by name here.
        var onDisk = Directory
            .GetFiles(fixturesRoot, "*.json", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(fixturesRoot, path).Replace('\\', '/'))
            .Where(relative => !relative.StartsWith("methods/", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(expected.Order(StringComparer.Ordinal).ToArray(), onDisk);
    }

    private static Update ParseWithTelegram(string json)
        => JsonSerializer.Deserialize<Update>(json, JsonBotAPI.Options)!;

    private static async Task<BotUpdate> ParseWithCnetAsync(string json)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        return await BotClient.DeserializeUpdateAsync(stream);
    }

    private static TelegramBotClient CreateTelegramClient(RecordingHttpHandler handler)
        => new(
            new TelegramBotClientOptions(Token) { RetryCount = 1, RetryThreshold = 0 },
            new HttpClient(handler));

    private static BotClient CreateCnetClient(RecordingHttpHandler handler)
        => new(Token, new HttpClient(handler), new Uri("https://api.telegram.org/"));

    private static string? ExtensionValue(BotMessage message, string key)
        => message.AdditionalData is not null && message.AdditionalData.TryGetValue(key, out var value)
            ? value.GetString()
            : null;

    private static List<string> PropertyNames(JsonElement element)
        => [.. element.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal)];
}
