using System.Text.Json;
using System.Text.Json.Nodes;
using Cnet.BotApi;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;

namespace Cnet.Tests;

/// <summary>
/// The engine's job is to put the same bytes on the wire as Telegram.Bot for the same call. These
/// tests drive both clients against the same recording handler and compare the normalised payloads,
/// so a field the engine forgets (the first draft dropped parse_mode, reply_markup and
/// reply_parameters) fails here instead of in a user's chat.
/// </summary>
public sealed class WireParityTests
{
    private const string Token = "123456:test-token";

    [Fact]
    public async Task SendMessageWithMarkupMatchesTelegramBot()
    {
        var telegramBody = await SendWithTelegramBotAsync();

        using var engine = JsonDocument.Parse(await SendWithEngineAsync());
        using var telegram = JsonDocument.Parse(telegramBody);

        Assert.Equal(Normalise(telegram.RootElement), Normalise(engine.RootElement));
    }

    [Fact]
    public async Task EditMessageWithMarkupMatchesTelegramBot()
    {
        var telegramHandler = RecordingHttpHandler.Serving(("editMessageText", "responses/edit_message.json"));
        var telegram = new TelegramBotClient(Token, new HttpClient(telegramHandler));
        await telegram.EditMessageText(
            100,
            5,
            "<b>edited</b>",
            parseMode: ParseMode.Html,
            replyMarkup: Keyboard(),
            linkPreviewOptions: LinkPreviewOptions.Disabled);

        var engineHandler = RecordingHttpHandler.Serving(("editMessageText", "responses/edit_message.json"));
        var engine = new BotClient(Token, new HttpClient(engineHandler));
        await engine.EditMessageTextAsync(100, 5, "<b>edited</b>", new EditMessageOptions
        {
            ParseMode = "Html",
            LinkPreviewOptions = BotLinkPreviewOptions.Disabled,
            ReplyMarkup = BotReplyMarkup.Inline(
                [new BotInlineKeyboardButton("A", CallbackData: "a"), new BotInlineKeyboardButton("B", Url: "https://example.com")]),
        });

        using var telegramBody = JsonDocument.Parse(telegramHandler.Single("editMessageText").Body!);
        using var engineBody = JsonDocument.Parse(engineHandler.Single("editMessageText").Body!);

        Assert.Equal(Normalise(telegramBody.RootElement), Normalise(engineBody.RootElement));
    }

    [Fact]
    public async Task SendPhotoWithCaptionAndMarkupMatchesTelegramBot()
    {
        var telegramHandler = RecordingHttpHandler.Serving(("sendPhoto", "responses/send_photo.json"));
        var telegram = new TelegramBotClient(Token, new HttpClient(telegramHandler));
        await telegram.SendPhoto(
            100,
            InputFile.FromString("AgACAgQAAxkBAAIB"),
            caption: "look",
            parseMode: ParseMode.Html,
            replyMarkup: Keyboard());

        var engineHandler = RecordingHttpHandler.Serving(("sendPhoto", "responses/send_photo.json"));
        var engine = new BotClient(Token, new HttpClient(engineHandler));
        await engine.SendPhotoAsync(100, "AgACAgQAAxkBAAIB", "look", new SendMessageOptions
        {
            ParseMode = "Html",
            ReplyMarkup = BotReplyMarkup.Inline(
                [new BotInlineKeyboardButton("A", CallbackData: "a"), new BotInlineKeyboardButton("B", Url: "https://example.com")]),
        });

        using var telegramBody = JsonDocument.Parse(telegramHandler.Single("sendPhoto").Body!);
        using var engineBody = JsonDocument.Parse(engineHandler.Single("sendPhoto").Body!);

        Assert.Equal(Normalise(telegramBody.RootElement), Normalise(engineBody.RootElement));
    }

    [Fact]
    public async Task StreamUploadSendsTheSameParametersAsTelegramBot()
    {
        var telegramHandler = RecordingHttpHandler.Serving(("sendDocument", "responses/send_document.json"));
        var telegram = new TelegramBotClient(Token, new HttpClient(telegramHandler));
        await telegram.SendDocument(
            100,
            InputFile.FromStream(new MemoryStream(FileBytes), "report.txt"),
            caption: "here",
            parseMode: ParseMode.Html);

        var engineHandler = RecordingHttpHandler.Serving(("sendDocument", "responses/send_document.json"));
        var engine = new BotClient(Token, new HttpClient(engineHandler));
        await using var stream = new MemoryStream(FileBytes);
        await engine.SendDocumentAsync(100, stream, "report.txt", "here", new SendMessageOptions { ParseMode = "Html" });

        var telegramParts = MultipartBody.Parse(telegramHandler.Single("sendDocument").Body!);
        var engineParts = MultipartBody.Parse(engineHandler.Single("sendDocument").Body!);

        Assert.Equal("100", engineParts["chat_id"]);
        Assert.Equal("here", engineParts["caption"]);
        Assert.Equal("Html", engineParts["parse_mode"]);

        // Telegram.Bot uploads through the attach:// scheme ("document" points at a part named "0"),
        // the engine sends the documented direct part. Same request, different multipart shape, so
        // the parameters and the bytes are compared and the shapes are asserted as they are.
        Assert.Equal("attach://0", telegramParts["document"]);
        Assert.Equal("cnet upload parity", telegramParts["0"]);
        Assert.Equal("cnet upload parity", engineParts["document"]);
        Assert.Equal(telegramParts["chat_id"], engineParts["chat_id"]);
        Assert.Equal(telegramParts["caption"], engineParts["caption"]);
        Assert.Equal(telegramParts["parse_mode"], engineParts["parse_mode"]);
    }

    [Fact]
    public async Task SendMediaGroupWithReferencesMatchesTelegramBot()
    {
        var telegramHandler = RecordingHttpHandler.Serving(("sendMediaGroup", "responses/send_media_group.json"));
        var telegram = new TelegramBotClient(Token, new HttpClient(telegramHandler));
        await telegram.SendMediaGroup(
            100,
            [
                new InputMediaPhoto(InputFile.FromString("AgACAgQAAxkBAAIC")) { Caption = "first", ParseMode = ParseMode.Html },
                new InputMediaPhoto(InputFile.FromString("AgACAgQAAxkBAAID")) { Caption = "second" },
            ],
            disableNotification: true);

        var engineHandler = RecordingHttpHandler.Serving(("sendMediaGroup", "responses/send_media_group.json"));
        var engine = new BotClient(Token, new HttpClient(engineHandler));
        var sent = await engine.SendMediaGroupAsync(
            100,
            [
                BotInputMedia.Photo("AgACAgQAAxkBAAIC", "first", "Html"),
                BotInputMedia.Photo("AgACAgQAAxkBAAID", "second"),
            ],
            disableNotification: true);

        using var telegramBody = JsonDocument.Parse(telegramHandler.Single("sendMediaGroup").Body!);
        using var engineBody = JsonDocument.Parse(engineHandler.Single("sendMediaGroup").Body!);

        Assert.Equal(Normalise(telegramBody.RootElement), Normalise(engineBody.RootElement));
        Assert.Equal(2, sent.Length);
        Assert.Equal("13579309885231724", sent[0].MediaGroupId);
    }

    private static readonly byte[] FileBytes = "cnet upload parity"u8.ToArray();

    private static async Task<string> SendWithTelegramBotAsync()
    {
        var handler = RecordingHttpHandler.Serving(("sendMessage", "responses/send_message.json"));
        var client = new TelegramBotClient(Token, new HttpClient(handler));

        await client.SendMessage(
            100,
            "<b>hi</b>",
            parseMode: ParseMode.Html,
            replyParameters: new ReplyParameters { MessageId = 5 },
            linkPreviewOptions: LinkPreviewOptions.Disabled,
            replyMarkup: Keyboard());

        return handler.Single("sendMessage").Body!;
    }

    private static async Task<string> SendWithEngineAsync()
    {
        var handler = RecordingHttpHandler.Serving(("sendMessage", "responses/send_message.json"));
        var client = new BotClient(Token, new HttpClient(handler));

        await client.SendMessageAsync(100, "<b>hi</b>", new SendMessageOptions
        {
            ParseMode = "Html",
            ReplyParameters = new BotReplyParameters(5),
            LinkPreviewOptions = BotLinkPreviewOptions.Disabled,
            ReplyMarkup = BotReplyMarkup.Inline(
                [new BotInlineKeyboardButton("A", CallbackData: "a"), new BotInlineKeyboardButton("B", Url: "https://example.com")]),
        });

        return handler.Single("sendMessage").Body!;
    }

    private static InlineKeyboardMarkup Keyboard()
        => new(InlineKeyboardButton.WithCallbackData("A", "a"), InlineKeyboardButton.WithUrl("B", "https://example.com"));

    /// <summary>Serialises an object with its properties sorted, so key order differences do not fail the test.</summary>
    private static string Normalise(JsonElement element) => Sort(JsonNode.Parse(element.GetRawText())!).ToJsonString();

    private static JsonNode Sort(JsonNode node) => node switch
    {
        JsonObject obj => new JsonObject(obj
            .OrderBy(property => property.Key, StringComparer.Ordinal)
            .Select(property => KeyValuePair.Create<string, JsonNode?>(property.Key, Sort(property.Value!)))),
        JsonArray array => new JsonArray([.. array.Select(item => Sort(item!))]),
        _ => node.DeepClone(),
    };
}
