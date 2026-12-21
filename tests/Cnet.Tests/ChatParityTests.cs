using System.Text.Json;
using Cnet.BotApi;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;

namespace Cnet.Tests;

/// <summary>
/// The messaging calls added in the second engine batch, checked the same way as the first: the
/// engine and Telegram.Bot are driven against the same recording handler and their request bodies
/// are compared with properties sorted.
/// </summary>
public sealed class ChatParityTests
{
    private const string Token = "123456:test-token";

    private static readonly (string Method, string Fixture)[] Routes =
    [
        ("forwardMessage", "responses/forward_message.json"),
        ("forwardMessages", "responses/forward_messages.json"),
        ("copyMessages", "responses/copy_messages.json"),
        ("sendVideo", "responses/send_video.json"),
        ("sendAudio", "responses/send_audio.json"),
        ("sendVoice", "responses/send_voice.json"),
        ("sendAnimation", "responses/send_animation.json"),
        ("sendLocation", "responses/send_location.json"),
        ("sendContact", "responses/send_contact.json"),
        ("editMessageCaption", "responses/edit_caption.json"),
        ("pinChatMessage", "responses/true.json"),
        ("unpinChatMessage", "responses/true.json"),
    ];

    [Fact]
    public async Task ForwardingMatchesTelegramBot()
    {
        await CompareAsync(
            "forwardMessage",
            bot => bot.ForwardMessage(100, 200, 53, disableNotification: true),
            client => client.ForwardMessageAsync(100, 200, 53, disableNotification: true));

        await CompareAsync(
            "forwardMessages",
            bot => bot.ForwardMessages(100, 200, [53, 54], disableNotification: true),
            client => client.ForwardMessagesAsync(100, 200, [53, 54], disableNotification: true));

        await CompareAsync(
            "copyMessages",
            bot => bot.CopyMessages(100, 200, [53, 54], removeCaption: true),
            client => client.CopyMessagesAsync(100, 200, [53, 54], removeCaption: true));
    }

    [Fact]
    public async Task MediaCaptionAndMarkupMatchTelegramBot()
    {
        foreach (var (method, send) in new (string, Func<ITelegramBotClient, Task>)[]
        {
            ("sendVideo", bot => bot.SendVideo(100, InputFile.FromString("BAACAgQAAxkBAAIB"), caption: "clip", parseMode: ParseMode.Html)),
            ("sendAudio", bot => bot.SendAudio(100, InputFile.FromString("CQACAgQAAxkBAAIB"), caption: "track", parseMode: ParseMode.Html)),
            ("sendVoice", bot => bot.SendVoice(100, InputFile.FromString("AwACAgQAAxkBAAIB"))),
            ("sendAnimation", bot => bot.SendAnimation(100, InputFile.FromString("CgACAgQAAxkBAAIB"), caption: "loop", parseMode: ParseMode.Html)),
        })
        {
            var telegram = Recording(Routes);
            await send(new TelegramBotClient(Token, new HttpClient(telegram)));

            var engineHandler = Recording(Routes);
            var client = new BotClient(Token, new HttpClient(engineHandler));
            await SendOnEngineAsync(client, method);

            Assert.Equal(
                Normalise(JsonDocument.Parse(telegram.Single(method).Body!).RootElement),
                Normalise(JsonDocument.Parse(engineHandler.Single(method).Body!).RootElement));
        }
    }

    [Fact]
    public async Task PositionalSendsMatchTelegramBot()
    {
        await CompareAsync(
            "sendLocation",
            bot => bot.SendLocation(100, 35.7, 51.4),
            client => client.SendLocationAsync(100, 35.7, 51.4));

        await CompareAsync(
            "sendContact",
            bot => bot.SendContact(100, "+15550001", "Ada"),
            client => client.SendContactAsync(100, "+15550001", "Ada"));
    }

    [Fact]
    public async Task CaptionEditsAndPinsMatchTelegramBot()
    {
        await CompareAsync(
            "editMessageCaption",
            bot => bot.EditMessageCaption(100, 53, "edited caption", parseMode: ParseMode.Html),
            client => client.EditMessageCaptionAsync(100, 53, "edited caption", parseMode: "Html"));

        await CompareAsync(
            "pinChatMessage",
            bot => bot.PinChatMessage(100, 53, disableNotification: true),
            client => client.PinChatMessageAsync(100, 53, disableNotification: true));

        await CompareAsync(
            "unpinChatMessage",
            bot => bot.UnpinChatMessage(100, 53),
            client => client.UnpinChatMessageAsync(100, 53));
    }

    [Fact]
    public async Task TheNewMethodsReturnParsedResults()
    {
        var client = new BotClient(Token, new HttpClient(Recording(Routes)));

        Assert.Equal(53, (await client.ForwardMessageAsync(100, 200, 53)).MessageId);
        Assert.Equal([54, 55], (await client.ForwardMessagesAsync(100, 200, [53, 54])).Select(id => id.MessageId));
        Assert.Equal([56, 57], (await client.CopyMessagesAsync(100, 200, [53, 54])).Select(id => id.MessageId));
        Assert.Equal(58, (await client.SendVideoAsync(100, "BAACAgQAAxkBAAIB", "clip", new SendMessageOptions { ParseMode = "Html" })).MessageId);
        Assert.Equal(62, (await client.SendLocationAsync(100, 35.7, 51.4)).MessageId);
        Assert.Equal(63, (await client.SendContactAsync(100, "+15550001", "Ada")).MessageId);
        Assert.Equal("edited caption", (await client.EditMessageCaptionAsync(100, 53, "edited caption")).Caption);
        Assert.True(await client.PinChatMessageAsync(100, 53));
        Assert.True(await client.UnpinChatMessageAsync(100, 53));
    }

    private static async Task SendOnEngineAsync(BotClient client, string method)
    {
        switch (method)
        {
            case "sendVideo":
                await client.SendVideoAsync(100, "BAACAgQAAxkBAAIB", "clip", new SendMessageOptions { ParseMode = "Html" });
                break;
            case "sendAudio":
                await client.SendAudioAsync(100, "CQACAgQAAxkBAAIB", "track", new SendMessageOptions { ParseMode = "Html" });
                break;
            case "sendVoice":
                await client.SendVoiceAsync(100, "AwACAgQAAxkBAAIB");
                break;
            case "sendAnimation":
                await client.SendAnimationAsync(100, "CgACAgQAAxkBAAIB", "loop", new SendMessageOptions { ParseMode = "Html" });
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(method), method, "Not a media method.");
        }
    }

    private static async Task CompareAsync(
        string method,
        Func<ITelegramBotClient, Task> telegramCall,
        Func<BotClient, Task> engineCall)
    {
        var telegram = Recording(Routes);
        await telegramCall(new TelegramBotClient(Token, new HttpClient(telegram)));

        var engineHandler = Recording(Routes);
        await engineCall(new BotClient(Token, new HttpClient(engineHandler)));

        Assert.Equal(
            Normalise(JsonDocument.Parse(telegram.Single(method).Body!).RootElement),
            Normalise(JsonDocument.Parse(engineHandler.Single(method).Body!).RootElement));
    }

    private static RecordingHttpHandler Recording((string Method, string Fixture)[] routes) => RecordingHttpHandler.Serving(routes);

    private static string Normalise(JsonElement element)
    {
        using var document = JsonDocument.Parse(element.GetRawText());
        return string.Join("|", document.RootElement.EnumerateObject()
            .OrderBy(property => property.Name, StringComparer.Ordinal)
            .Select(property => property.Name + "=" + property.Value.GetRawText()));
    }
}
