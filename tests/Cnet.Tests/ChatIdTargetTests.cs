using System.Text.Json;
using Cnet.BotApi;
using Cnet.TelegramBot;
using Telegram.Bot;
using Telegram.Bot.Types;

namespace Cnet.Tests;

/// <summary>
/// Telegram documents <c>chat_id</c> as "Integer or String", so a public channel or group can be
/// addressed as <c>@username</c>. These tests hold both forms to the wire: a number stays a number,
/// a username stays a string, and the adapter no longer refuses the second form.
/// </summary>
public sealed class ChatIdTargetTests
{
    [Fact]
    public async Task ANumericChatTravelsAsANumber()
    {
        var handler = RecordingHttpHandler.Serving(("sendMessage", "methods/sendMessage.json"));
        var client = new BotClient("123:test", new HttpClient(handler));

        await client.SendMessageAsync(100, "hi");

        using var body = JsonDocument.Parse(handler.Single("sendMessage").Body!);
        Assert.Equal(JsonValueKind.Number, body.RootElement.GetProperty("chat_id").ValueKind);
        Assert.Equal(100, body.RootElement.GetProperty("chat_id").GetInt64());
    }

    [Fact]
    public async Task AUsernameChatTravelsAsAString()
    {
        var handler = RecordingHttpHandler.Serving(("sendMessage", "methods/sendMessage.json"));
        var client = new BotClient("123:test", new HttpClient(handler));

        await client.SendMessageAsync("@cnet_channel", "hi");

        using var body = JsonDocument.Parse(handler.Single("sendMessage").Body!);
        Assert.Equal(JsonValueKind.String, body.RootElement.GetProperty("chat_id").ValueKind);
        Assert.Equal("@cnet_channel", body.RootElement.GetProperty("chat_id").GetString());
    }

    [Fact]
    public async Task TheAdapterForwardsAUsernameUnchanged()
    {
        var handler = RecordingHttpHandler.Serving(("sendMessage", "responses/send_message.json"));
        var bot = new TelegramBotAdapter(new BotClient("123:test", new HttpClient(handler)));

        await bot.SendMessage(new ChatId("@cnet_channel"), "hi");

        using var body = JsonDocument.Parse(handler.Single("sendMessage").Body!);
        Assert.Equal("@cnet_channel", body.RootElement.GetProperty("chat_id").GetString());
    }

    [Fact]
    public void TheTypeKeepsTheTwoFormsApart()
    {
        BotChatId numeric = 42;
        BotChatId username = "@cnet_channel";
        BotChatId digits = "42";

        Assert.True(numeric.IsNumeric);
        Assert.Equal(42, numeric.Id);
        Assert.Null(numeric.Username);

        Assert.False(username.IsNumeric);
        Assert.Equal("@cnet_channel", username.Username);
        Assert.Throws<InvalidOperationException>(() => username.Id);

        // A string of digits is still an id, so callers do not have to normalise what they were given.
        Assert.True(digits.IsNumeric);
        Assert.Equal(numeric, digits);
    }

    [Fact]
    public void TheTwoFormsRoundTripThroughJson()
    {
        var options = new JsonSerializerOptions();

        Assert.Equal("""42""", JsonSerializer.Serialize(new BotChatId(42), options));
        Assert.Equal("\"@cnet_channel\"", JsonSerializer.Serialize(new BotChatId("@cnet_channel"), options));

        Assert.Equal(new BotChatId(42), JsonSerializer.Deserialize<BotChatId>("42", options));
        Assert.Equal(new BotChatId("@cnet_channel"), JsonSerializer.Deserialize<BotChatId>("\"@cnet_channel\"", options));
    }
}
