using System.Text.Json;
using Cnet.BotApi;
using Telegram.Bot;
using Telegram.Bot.Types;

namespace Cnet.Tests;

/// <summary>
/// The administration family: reading chats and members, moderation, and invite links. Same method as
/// the other batches — a fixture for the response and the same request body as Telegram.Bot.
/// </summary>
public sealed class AdminParityTests
{
    private const string Token = "123456:test-token";

    private static readonly (string Method, string Fixture)[] Routes =
    [
        ("getChat", "responses/get_chat.json"),
        ("getChatMember", "responses/get_chat_member.json"),
        ("getChatAdministrators", "responses/get_chat_administrators.json"),
        ("getChatMemberCount", "responses/get_chat_member_count.json"),
        ("banChatMember", "responses/true.json"),
        ("unbanChatMember", "responses/true.json"),
        ("restrictChatMember", "responses/true.json"),
        ("promoteChatMember", "responses/true.json"),
        ("leaveChat", "responses/true.json"),
        ("setChatTitle", "responses/true.json"),
        ("setChatDescription", "responses/true.json"),
        ("createChatInviteLink", "responses/create_chat_invite_link.json"),
    ];

    [Fact]
    public async Task ReadingAChatMatchesTelegramBot()
    {
        await CompareAsync(
            "getChat",
            bot => bot.GetChat(100),
            client => client.GetChatAsync(100));

        await CompareAsync(
            "getChatMember",
            bot => bot.GetChatMember(100, 200),
            client => client.GetChatMemberAsync(100, 200));

        await CompareAsync(
            "getChatAdministrators",
            bot => bot.GetChatAdministrators(100),
            client => client.GetChatAdministratorsAsync(100));

        await CompareAsync(
            "getChatMemberCount",
            bot => bot.GetChatMemberCount(100),
            client => client.GetChatMemberCountAsync(100));
    }

    [Fact]
    public async Task ModerationMatchesTelegramBot()
    {
        await CompareAsync(
            "banChatMember",
            bot => bot.BanChatMember(100, 200, revokeMessages: true),
            client => client.BanChatMemberAsync(100, 200, revokeMessages: true));

        await CompareAsync(
            "unbanChatMember",
            bot => bot.UnbanChatMember(100, 200, onlyIfBanned: true),
            client => client.UnbanChatMemberAsync(100, 200, onlyIfBanned: true));

        // restrictChatMember is compared field by field: Telegram.Bot drops a permission set to false,
        // the engine sends it, and only the explicit false removes a right on Telegram's side.
        var restrictHandler = RecordingHttpHandler.Serving(Routes);
        await new BotClient(Token, new HttpClient(restrictHandler)).RestrictChatMemberAsync(
            100,
            200,
            new BotChatPermissions { CanSendMessages = false, CanSendOtherMessages = false });

        using var restrict = JsonDocument.Parse(restrictHandler.Single("restrictChatMember").Body!);
        Assert.Equal(100, restrict.RootElement.GetProperty("chat_id").GetInt64());
        Assert.Equal(200, restrict.RootElement.GetProperty("user_id").GetInt64());
        Assert.False(restrict.RootElement.GetProperty("permissions").GetProperty("can_send_messages").GetBoolean());
        Assert.False(restrict.RootElement.GetProperty("permissions").GetProperty("can_send_other_messages").GetBoolean());

        await CompareAsync(
            "leaveChat",
            bot => bot.LeaveChat(100),
            client => client.LeaveChatAsync(100));

        await CompareAsync(
            "setChatTitle",
            bot => bot.SetChatTitle(100, "new title"),
            client => client.SetChatTitleAsync(100, "new title"));

        await CompareAsync(
            "setChatDescription",
            bot => bot.SetChatDescription(100, "described"),
            client => client.SetChatDescriptionAsync(100, "described"));
    }

    [Fact]
    public async Task PromotionAndInviteLinksMatchTelegramBot()
    {
        await CompareAsync(
            "promoteChatMember",
            bot => bot.PromoteChatMember(100, 200, canManageChat: true, canPinMessages: true),
            client => client.PromoteChatMemberAsync(100, 200, new BotChatAdminRights { CanManageChat = true, CanPinMessages = true }));

        await CompareAsync(
            "createChatInviteLink",
            bot => bot.CreateChatInviteLink(100, name: "campaign", memberLimit: 10),
            client => client.CreateChatInviteLinkAsync(100, name: "campaign", memberLimit: 10));
    }

    [Fact]
    public async Task TheAdminMethodsReturnParsedResults()
    {
        var client = new BotClient(Token, new HttpClient(RecordingHttpHandler.Serving(Routes)));

        Assert.Equal("cnet lab", (await client.GetChatAsync(100)).Title);
        Assert.Equal("administrator", (await client.GetChatMemberAsync(100, 200)).Status);
        Assert.Equal(2, (await client.GetChatAdministratorsAsync(100)).Length);
        Assert.Equal(42, await client.GetChatMemberCountAsync(100));
        Assert.True(await client.BanChatMemberAsync(100, 200));
        Assert.True(await client.RestrictChatMemberAsync(100, 200, BotChatPermissions.Muted));
        Assert.Equal("https://t.me/+abc", (await client.CreateChatInviteLinkAsync(100)).InviteLink);
    }

    private static async Task CompareAsync(
        string method,
        Func<ITelegramBotClient, Task> telegramCall,
        Func<BotClient, Task> engineCall)
    {
        var telegram = RecordingHttpHandler.Serving(Routes);
        await telegramCall(new TelegramBotClient(Token, new HttpClient(telegram)));

        var engineHandler = RecordingHttpHandler.Serving(Routes);
        await engineCall(new BotClient(Token, new HttpClient(engineHandler)));

        using var telegramBody = JsonDocument.Parse(telegram.Single(method).Body!);
        using var engineBody = JsonDocument.Parse(engineHandler.Single(method).Body!);

        Assert.Equal(Normalise(telegramBody.RootElement), Normalise(engineBody.RootElement));
    }

    private static string Normalise(JsonElement element)
        => string.Join("|", element.EnumerateObject()
            .OrderBy(property => property.Name, StringComparer.Ordinal)
            .Select(property => property.Name + "=" + property.Value.GetRawText()));
}
