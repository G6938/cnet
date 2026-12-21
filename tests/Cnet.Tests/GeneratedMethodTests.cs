using System.Text.Json;
using Cnet.BotApi;

namespace Cnet.Tests;

/// <summary>
/// The generated surface has to work, not just compile: each of these calls serialises its parameters,
/// sends them to the documented method, and parses the documented result — typed where the engine
/// models the type, raw <see cref="JsonElement"/> where it does not yet.
/// </summary>
public sealed class GeneratedMethodTests
{
    private const string Token = "123456:test-token";

    private static readonly (string Method, string Fixture)[] Routes =
    [
        ("sendDice", "responses/send_dice.json"),
        ("sendPoll", "responses/send_poll.json"),
        ("deleteMessages", "responses/true.json"),
        ("revokeChatInviteLink", "responses/revoke_chat_invite_link.json"),
        ("getMyStarBalance", "responses/get_my_star_balance.json"),
    ];

    [Fact]
    public async Task AGeneratedMessageSendParsesTheTypedResult()
    {
        var handler = RecordingHttpHandler.Serving(Routes);
        var client = new BotClient(Token, new HttpClient(handler));

        var message = await client.SendDiceAsync(chat_id: 100, emoji: "🎲");

        Assert.Equal(64, message.MessageId);
        using var body = JsonDocument.Parse(handler.Single("sendDice").Body!);
        Assert.Equal(100, body.RootElement.GetProperty("chat_id").GetInt64());
        Assert.Equal("🎲", body.RootElement.GetProperty("emoji").GetString());
    }

    [Fact]
    public async Task AGeneratedBulkDeleteSendsTheIds()
    {
        var handler = RecordingHttpHandler.Serving(Routes);
        var client = new BotClient(Token, new HttpClient(handler));

        Assert.True(await client.DeleteMessagesAsync(chat_id: 100, message_ids: [61, 62]));

        using var body = JsonDocument.Parse(handler.Single("deleteMessages").Body!);
        Assert.Equal(2, body.RootElement.GetProperty("message_ids").GetArrayLength());
    }

    [Fact]
    public async Task AGeneratedPollSendCarriesItsParameters()
    {
        var handler = RecordingHttpHandler.Serving(Routes);
        var client = new BotClient(Token, new HttpClient(handler));

        var message = await client.SendPollAsync(
            chat_id: 100,
            question: "lunch?",
            options: [new BotInputPollOption { Text = "pizza" }, new BotInputPollOption { Text = "sushi" }]);

        Assert.Equal(65, message.MessageId);
        using var body = JsonDocument.Parse(handler.Single("sendPoll").Body!);
        Assert.Equal("lunch?", body.RootElement.GetProperty("question").GetString());
        Assert.Equal(2, body.RootElement.GetProperty("options").GetArrayLength());
    }

    [Fact]
    public async Task AGeneratedMethodBindsItsDocumentedTypes()
    {
        var handler = RecordingHttpHandler.Serving(Routes);
        var client = new BotClient(Token, new HttpClient(handler));

        var balance = await client.GetMyStarBalanceAsync();

        Assert.Equal(100, balance.Amount);
        Assert.Equal(5, balance.NanostarAmount);

        var link = await client.RevokeChatInviteLinkAsync(chat_id: 100, invite_link: "https://t.me/+abc");
        Assert.Equal("https://t.me/+revoked", link.InviteLink);
    }
}
