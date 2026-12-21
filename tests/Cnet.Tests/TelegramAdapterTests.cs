using System.Net;
using System.Text.Json;
using Cnet.BotApi;
using Cnet.TelegramBot;
using Telegram.Bot;
using Telegram.Bot.Exceptions;
using Telegram.Bot.Requests;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;

namespace Cnet.Tests;

/// <summary>
/// The adapter exists so the runtime can run on the cnet engine without touching a handler. These
/// tests pin the two halves of that promise: the models survive a round trip, and the wire requests
/// match what Telegram.Bot itself would send.
/// </summary>
public sealed class TelegramAdapterTests
{
    private const string Token = "123456:test-token";

    [Theory]
    [InlineData("text")]
    [InlineData("media_group")]
    [InlineData("callback")]
    public void UpdateRoundTripsThroughBothModels(string fixture)
    {
        var original = ParseWithTelegram(fixture);

        var cnet = original.ToCnet();
        var roundTripped = cnet.ToTelegram();

        Assert.Equal(original.Id, roundTripped.Id);
        Assert.Equal(original.Message?.Id, roundTripped.Message?.Id);
        Assert.Equal(original.Message?.Chat.Id, roundTripped.Message?.Chat.Id);
        Assert.Equal(original.Message?.Text, roundTripped.Message?.Text);
        Assert.Equal(original.Message?.MediaGroupId, roundTripped.Message?.MediaGroupId);
        Assert.Equal(original.Message?.From?.Id, roundTripped.Message?.From?.Id);
        Assert.Equal(original.CallbackQuery?.Id, roundTripped.CallbackQuery?.Id);
        Assert.Equal(original.CallbackQuery?.Data, roundTripped.CallbackQuery?.Data);
        Assert.Equal(
            original.Message?.Date,
            roundTripped.Message?.Date);
    }

    [Fact]
    public void ChatTypesMapBothWays()
    {
        foreach (var type in new[] { ChatType.Private, ChatType.Group, ChatType.Supergroup, ChatType.Channel })
        {
            var chat = new Chat { Id = 1, Type = type };
            Assert.Equal(type, chat.ToCnet().ToTelegram().Type);
        }
    }

    [Fact]
    public async Task AdapterServesGetMeLikeTelegramBot()
    {
        var handler = RecordingHttpHandler.Serving(("getMe", "responses/get_me.json"));
        var adapter = CreateAdapter(handler);

        var me = await adapter.GetMe();
        var direct = await CreateTelegramClient(handler).GetMe();

        Assert.Equal(direct.Id, me.Id);
        Assert.Equal(direct.Username, me.Username);
        Assert.True(me.IsBot);
    }

    [Fact]
    public async Task AdapterLearnsItsBotIdFromGetMe()
    {
        var handler = RecordingHttpHandler.Serving(("getMe", "responses/get_me.json"));
        var adapter = new TelegramBotAdapter(new BotClient(Token, new HttpClient(handler)));

        Assert.Equal(0, adapter.BotId);

        await adapter.GetMe();

        Assert.Equal(100000000, adapter.BotId);
    }

    [Fact]
    public async Task AdapterBoundsAPollWithItsTimeout()
    {
        var adapter = new TelegramBotAdapter(new BotClient(Token, new HttpClient(new StallingHandler())))
        {
            Timeout = TimeSpan.FromMilliseconds(100),
        };

        var started = Environment.TickCount64;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => adapter.GetUpdates());

        Assert.True(Environment.TickCount64 - started < 5000, "The poll outlived the adapter's timeout.");
    }

    /// <summary>A server that accepts the request and never answers, the way a stalled poll behaves.</summary>
    private sealed class StallingHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task AdapterServesGetUpdatesLikeTelegramBot()
    {
        var handler = RecordingHttpHandler.Serving(("getUpdates", "responses/get_updates.json"));
        var adapter = CreateAdapter(handler);

        var mapped = await adapter.GetUpdates();
        var direct = await CreateTelegramClient(handler).GetUpdates();

        Assert.Equal(direct.Length, mapped.Length);

        for (var index = 0; index < direct.Length; index++)
        {
            Assert.Equal(direct[index].Id, mapped[index].Id);
            Assert.Equal(direct[index].Message?.Id, mapped[index].Message?.Id);
            Assert.Equal(direct[index].Message?.Text, mapped[index].Message?.Text);
            Assert.Equal(direct[index].CallbackQuery?.Data, mapped[index].CallbackQuery?.Data);
        }
    }

    [Fact]
    public async Task AdapterSendsTheSameSendMessageBody()
    {
        var handler = RecordingHttpHandler.Serving(("sendMessage", "responses/send_message.json"));

        await CreateTelegramClient(handler).SendMessage(new ChatId(100000001L), "hello");
        await CreateAdapter(handler).SendMessage(new ChatId(100000001L), "hello");

        var telegramBody = handler.Requests[0].Body;
        var adapterBody = handler.Requests[1].Body;

        Assert.NotNull(telegramBody);
        Assert.NotNull(adapterBody);

        // JSON object key order is not part of the contract, so compare the flattened pairs.
        Assert.Equal(Flatten(telegramBody), Flatten(adapterBody));
    }

    [Fact]
    public async Task AdapterMapsChatActionToItsApiName()
    {
        var handler = RecordingHttpHandler.Serving(("sendChatAction", "responses/true.json"));

        await CreateAdapter(handler).SendChatAction(new ChatId(1), ChatAction.UploadPhoto);

        var body = handler.Single("sendChatAction").Body;
        Assert.Contains("\"upload_photo\"", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AdapterForwardsUnmappedMethodsThroughTheRawPath()
    {
        var handler = RecordingHttpHandler.Serving(
            ("sendPoll", "methods/sendPoll.json"),
            ("setMyCommands", "responses/true.json"),
            ("createForumTopic", "methods/createForumTopic.json"));
        var bot = new TelegramBotAdapter(new BotClient(Token, new HttpClient(handler)));

        var poll = await bot.SendPoll(100, "lunch?", [new InputPollOption("pizza"), new InputPollOption("sushi")], cancellationToken: default);
        Assert.Equal(7, poll.MessageId);

        await bot.SetMyCommands([new Telegram.Bot.Types.BotCommand { Command = "start", Description = "start" }], cancellationToken: default);

        using var pollBody = JsonDocument.Parse(handler.Single("sendPoll").Body!);
        Assert.Equal(100, pollBody.RootElement.GetProperty("chat_id").GetInt64());
        Assert.Equal("lunch?", pollBody.RootElement.GetProperty("question").GetString());
        Assert.Equal(2, pollBody.RootElement.GetProperty("options").GetArrayLength());

        using var commands = JsonDocument.Parse(handler.Single("setMyCommands").Body!);
        Assert.Equal("start", commands.RootElement.GetProperty("commands")[0].GetProperty("command").GetString());
    }

    [Fact]
    public async Task AdapterUploadsTheStickerFileAsMultipart()
    {
        var handler = RecordingHttpHandler.Serving(("uploadStickerFile", "methods/uploadStickerFile.json"));
        var bot = new TelegramBotAdapter(new BotClient(Token, new HttpClient(handler)));

        await using var stream = new MemoryStream("sticker"u8.ToArray());

        var file = await bot.UploadStickerFile(100, InputFile.FromStream(stream, "s.webp"), StickerFormat.Static, cancellationToken: default);

        Assert.NotNull(file);

        var sent = handler.Single("uploadStickerFile");
        Assert.Equal("multipart/form-data", sent.ContentType);
        Assert.Contains("name=sticker; filename=s.webp", sent.Body, StringComparison.Ordinal);
        Assert.Contains("static", sent.Body, StringComparison.Ordinal);

        // The bytes travel with the request; a reference would arrive at Telegram without them.
        Assert.Contains("sticker", sent.Body, StringComparison.Ordinal);
        Assert.True(stream.CanRead, "The caller's stream stays open.");
    }

    private static List<string> Flatten(string json)
    {
        using var document = System.Text.Json.JsonDocument.Parse(json);
        return [.. document.RootElement
            .EnumerateObject()
            .Select(property => property.Name + "=" + property.Value.ToString())
            .Order(StringComparer.Ordinal)];
    }

    private static Update ParseWithTelegram(string fixture)
        => System.Text.Json.JsonSerializer.Deserialize<Update>(
               Fixtures.Read($"updates/{fixture}.json"),
               JsonBotAPI.Options)!;

    private static TelegramBotClient CreateTelegramClient(RecordingHttpHandler handler)
        => new(
            new TelegramBotClientOptions(Token) { RetryCount = 1, RetryThreshold = 0 },
            new HttpClient(handler));

    private static TelegramBotAdapter CreateAdapter(RecordingHttpHandler handler)
        => new(new BotClient(Token, new HttpClient(handler), new Uri("https://api.telegram.org/")));

    [Fact]
    public async Task AdapterSendsMediaAndCopiesAsFileReferences()
    {
        var handler = RecordingHttpHandler.Serving(
            ("sendPhoto", "responses/send_photo.json"),
            ("sendDocument", "responses/send_document.json"),
            ("copyMessage", "responses/copy_message.json"),
            ("sendSticker", "responses/send_sticker.json"));

        var bot = new TelegramBotAdapter(new BotClient(Token, new HttpClient(handler)));

        await bot.SendPhoto(100, InputFile.FromString("AgACAgQAAxkBAAIB"), caption: "look", cancellationToken: default);
        await bot.SendDocument(100, InputFile.FromString("BQACAgQAAxkBAAIB"), cancellationToken: default);
        await bot.SendSticker(100, InputFile.FromString("CAACAgQAAxkBAAIB"), cancellationToken: default);
        var copied = await bot.CopyMessage(100, 200, 46, cancellationToken: default);

        using var photo = JsonDocument.Parse(handler.Single("sendPhoto").Body!);
        Assert.Equal("AgACAgQAAxkBAAIB", photo.RootElement.GetProperty("photo").GetString());
        Assert.Equal("look", photo.RootElement.GetProperty("caption").GetString());

        using var document = JsonDocument.Parse(handler.Single("sendDocument").Body!);
        Assert.Equal("BQACAgQAAxkBAAIB", document.RootElement.GetProperty("document").GetString());

        using var copy = JsonDocument.Parse(handler.Single("copyMessage").Body!);
        Assert.Equal(200, copy.RootElement.GetProperty("from_chat_id").GetInt64());
        Assert.Equal(46, copy.RootElement.GetProperty("message_id").GetInt32());
        Assert.Equal(50, copied.Id);

    }

    [Fact]
    public async Task AdapterUploadsAStreamAsMultipart()
    {
        var handler = RecordingHttpHandler.Serving(("sendPhoto", "responses/send_photo.json"));
        var bot = new TelegramBotAdapter(new BotClient(Token, new HttpClient(handler)));

        await using var stream = new MemoryStream("fake-image"u8.ToArray());
        await bot.SendPhoto(100, InputFile.FromStream(stream, "photo.png"), caption: "look", cancellationToken: default);

        var captured = handler.Single("sendPhoto");
        Assert.Equal("multipart/form-data", captured.ContentType);

        var parts = MultipartBody.Parse(captured.Body!);
        Assert.Equal("fake-image", parts["photo"]);
        Assert.Equal("look", parts["caption"]);
        Assert.Equal("100", parts["chat_id"]);
        Assert.Contains("photo.png", captured.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AdapterMapsAlbumsAndKeyboardOnlyEdits()
    {
        var handler = RecordingHttpHandler.Serving(
            ("sendMediaGroup", "responses/send_media_group.json"),
            ("editMessageReplyMarkup", "responses/edit_message.json"));
        var bot = new TelegramBotAdapter(new BotClient(Token, new HttpClient(handler)));

        var album = await bot.SendMediaGroup(
            100,
            [
                new InputMediaPhoto(InputFile.FromString("AgACAgQAAxkBAAIC")) { Caption = "first" },
                new InputMediaPhoto(InputFile.FromString("AgACAgQAAxkBAAID")),
            ],
            cancellationToken: default);

        Assert.Equal(2, album.Length);
        Assert.Equal(51, album[0].MessageId);
        Assert.Equal(52, album[1].MessageId);

        using var albumBody = JsonDocument.Parse(handler.Single("sendMediaGroup").Body!);
        var items = albumBody.RootElement.GetProperty("media");
        Assert.Equal(2, items.GetArrayLength());
        Assert.Equal("photo", items[0].GetProperty("type").GetString());
        Assert.Equal("AgACAgQAAxkBAAIC", items[0].GetProperty("media").GetString());

        await bot.EditMessageReplyMarkup(
            100,
            51,
            new Telegram.Bot.Types.ReplyMarkups.InlineKeyboardMarkup(
                Telegram.Bot.Types.ReplyMarkups.InlineKeyboardButton.WithCallbackData("A", "a")),
            cancellationToken: default);

        using var markupBody = JsonDocument.Parse(handler.Single("editMessageReplyMarkup").Body!);
        var button = markupBody.RootElement.GetProperty("reply_markup").GetProperty("inline_keyboard")[0][0];
        Assert.Equal("a", button.GetProperty("callback_data").GetString());
    }

    [Fact]
    public async Task AdapterTranslatesEngineErrorsToTelegramsExceptionType()
    {
        var handler = RecordingHttpHandler.Serving(("sendMessage", "errors/429.json"));
        var bot = new TelegramBotAdapter(new BotClient(Token, new HttpClient(handler)));

        var error = await Assert.ThrowsAsync<ApiRequestException>(
            () => bot.SendMessage(100, "hello", cancellationToken: default));

        Assert.Equal(3, error.Parameters?.RetryAfter);
        Assert.Contains("Too Many Requests", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AdapterCarriesForwardingCopyingAndPositionalSends()
    {
        var handler = RecordingHttpHandler.Serving(
            ("forwardMessage", "responses/forward_message.json"),
            ("forwardMessages", "responses/forward_messages.json"),
            ("copyMessages", "responses/copy_messages.json"),
            ("sendVideo", "responses/send_video.json"),
            ("sendLocation", "responses/send_location.json"),
            ("sendContact", "responses/send_contact.json"),
            ("editMessageCaption", "responses/edit_caption.json"),
            ("pinChatMessage", "responses/true.json"),
            ("unpinChatMessage", "responses/true.json"));
        var bot = new TelegramBotAdapter(new BotClient(Token, new HttpClient(handler)));

        Assert.Equal(53, (await bot.ForwardMessage(100, 200, 53, cancellationToken: default)).MessageId);
        Assert.Equal([54, 55], (await bot.ForwardMessages(100, 200, [53, 54], cancellationToken: default)).Select(id => id.Id));
        Assert.Equal([56, 57], (await bot.CopyMessages(100, 200, [53, 54], cancellationToken: default)).Select(id => id.Id));
        Assert.Equal(58, (await bot.SendVideo(100, InputFile.FromString("BAACAgQAAxkBAAIB"), caption: "clip", cancellationToken: default)).MessageId);
        Assert.Equal(62, (await bot.SendLocation(100, 35.7, 51.4, cancellationToken: default)).MessageId);
        Assert.Equal(63, (await bot.SendContact(100, "+15550001", "Ada", cancellationToken: default)).MessageId);
        Assert.Equal("edited caption", (await bot.EditMessageCaption(100, 53, "edited caption", cancellationToken: default)).Caption);
        await bot.PinChatMessage(100, 53, cancellationToken: default);
        await bot.UnpinChatMessage(100, 53, cancellationToken: default);

        using var forward = JsonDocument.Parse(handler.Single("forwardMessages").Body!);
        Assert.Equal(200, forward.RootElement.GetProperty("from_chat_id").GetInt64());
        Assert.Equal(2, forward.RootElement.GetProperty("message_ids").GetArrayLength());

        using var video = JsonDocument.Parse(handler.Single("sendVideo").Body!);
        Assert.Equal("BAACAgQAAxkBAAIB", video.RootElement.GetProperty("video").GetString());
        Assert.Equal("clip", video.RootElement.GetProperty("caption").GetString());

        using var pin = JsonDocument.Parse(handler.Single("pinChatMessage").Body!);
        Assert.Equal(53, pin.RootElement.GetProperty("message_id").GetInt32());

        using var location = JsonDocument.Parse(handler.Single("sendLocation").Body!);
        Assert.Equal(35.7, Math.Round(location.RootElement.GetProperty("latitude").GetDouble(), 1));
        Assert.Equal(51.4, Math.Round(location.RootElement.GetProperty("longitude").GetDouble(), 1));
    }

    [Fact]
    public async Task AdapterCarriesTheModerationCalls()
    {
        var handler = RecordingHttpHandler.Serving(
            ("banChatMember", "responses/true.json"),
            ("unbanChatMember", "responses/true.json"),
            ("restrictChatMember", "responses/true.json"),
            ("promoteChatMember", "responses/true.json"),
            ("leaveChat", "responses/true.json"),
            ("setChatTitle", "responses/true.json"),
            ("setChatDescription", "responses/true.json"),
            ("getChatMemberCount", "responses/get_chat_member_count.json"),
            ("createChatInviteLink", "responses/create_chat_invite_link.json"));
        var bot = new TelegramBotAdapter(new BotClient(Token, new HttpClient(handler)));

        await bot.BanChatMember(100, 200, revokeMessages: true, cancellationToken: default);
        await bot.UnbanChatMember(100, 200, cancellationToken: default);
        await bot.RestrictChatMember(100, 200, new ChatPermissions { CanSendMessages = false }, cancellationToken: default);
        await bot.PromoteChatMember(100, 200, canManageChat: true, cancellationToken: default);
        await bot.LeaveChat(100, cancellationToken: default);
        await bot.SetChatTitle(100, "new title", cancellationToken: default);
        await bot.SetChatDescription(100, "described", cancellationToken: default);
        Assert.Equal(42, await bot.GetChatMemberCount(100, cancellationToken: default));

        var link = await bot.CreateChatInviteLink(100, name: "campaign", cancellationToken: default);
        Assert.Equal("https://t.me/+abc", link.InviteLink);
        Assert.Equal("campaign", link.Name);

        using var restrict = JsonDocument.Parse(handler.Single("restrictChatMember").Body!);
        Assert.False(restrict.RootElement.GetProperty("permissions").GetProperty("can_send_messages").GetBoolean());

        using var promote = JsonDocument.Parse(handler.Single("promoteChatMember").Body!);
        Assert.True(promote.RootElement.GetProperty("can_manage_chat").GetBoolean());
    }
}
