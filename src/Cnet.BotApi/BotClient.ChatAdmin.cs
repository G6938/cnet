using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cnet.BotApi;

/// <summary>
/// Chat administration: reading a chat and its members, and the moderation calls a runtime needs.
/// Member and permission objects keep fields the model does not know in extension data, because
/// Telegram adds rights to them most releases.
/// </summary>
public sealed partial class BotClient
{
    public Task<BotChat> GetChatAsync(BotChatId chatId, CancellationToken cancellationToken = default)
        => SendAsync("getChat", new ChatIdRequest(chatId), AdminJsonContext.Default.ChatIdRequest, AdminJsonContext.Default.ApiResponseBotChat, cancellationToken);

    public Task<BotChatMember> GetChatMemberAsync(BotChatId chatId, long userId, CancellationToken cancellationToken = default)
        => SendAsync("getChatMember", new ChatMemberRequest(chatId, userId), AdminJsonContext.Default.ChatMemberRequest, AdminJsonContext.Default.ApiResponseBotChatMember, cancellationToken);

    public Task<BotChatMember[]> GetChatAdministratorsAsync(BotChatId chatId, CancellationToken cancellationToken = default)
        => SendAsync(
            "getChatAdministrators",
            new ChatIdRequest(chatId),
            AdminJsonContext.Default.ChatIdRequest,
            AdminJsonContext.Default.ApiResponseBotChatMemberArray,
            cancellationToken);

    public Task<int> GetChatMemberCountAsync(BotChatId chatId, CancellationToken cancellationToken = default)
        => SendAsync("getChatMemberCount", new ChatIdRequest(chatId), AdminJsonContext.Default.ChatIdRequest, AdminJsonContext.Default.ApiResponseInt32, cancellationToken);

    public Task<bool> BanChatMemberAsync(
        BotChatId chatId,
        long userId,
        int? untilDate = null,
        bool? revokeMessages = null,
        CancellationToken cancellationToken = default)
        => SendAsync(
            "banChatMember",
            new BanChatMemberRequest(chatId, userId) { UntilDate = untilDate, RevokeMessages = revokeMessages },
            AdminJsonContext.Default.BanChatMemberRequest,
            AdminJsonContext.Default.ApiResponseBoolean,
            cancellationToken);

    public Task<bool> UnbanChatMemberAsync(
        BotChatId chatId,
        long userId,
        bool? onlyIfBanned = null,
        CancellationToken cancellationToken = default)
        => SendAsync(
            "unbanChatMember",
            new UnbanChatMemberRequest(chatId, userId) { OnlyIfBanned = onlyIfBanned },
            AdminJsonContext.Default.UnbanChatMemberRequest,
            AdminJsonContext.Default.ApiResponseBoolean,
            cancellationToken);

    public Task<bool> RestrictChatMemberAsync(
        BotChatId chatId,
        long userId,
        BotChatPermissions permissions,
        bool? useIndependentChatPermissions = null,
        int? untilDate = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(permissions);

        return SendAsync(
            "restrictChatMember",
            new RestrictChatMemberRequest(chatId, userId, permissions)
            {
                UseIndependentChatPermissions = useIndependentChatPermissions,
                UntilDate = untilDate,
            },
            AdminJsonContext.Default.RestrictChatMemberRequest,
            AdminJsonContext.Default.ApiResponseBoolean,
            cancellationToken);
    }

    public Task<bool> PromoteChatMemberAsync(
        BotChatId chatId,
        long userId,
        BotChatAdminRights rights,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rights);

        return SendAsync(
            "promoteChatMember",
            new PromoteChatMemberRequest(chatId, userId)
            {
                IsAnonymous = rights.IsAnonymous,
                CanManageChat = rights.CanManageChat,
                CanDeleteMessages = rights.CanDeleteMessages,
                CanManageVideoChats = rights.CanManageVideoChats,
                CanRestrictMembers = rights.CanRestrictMembers,
                CanPromoteMembers = rights.CanPromoteMembers,
                CanChangeInfo = rights.CanChangeInfo,
                CanInviteUsers = rights.CanInviteUsers,
                CanPostMessages = rights.CanPostMessages,
                CanEditMessages = rights.CanEditMessages,
                CanPinMessages = rights.CanPinMessages,
                CanManageTopics = rights.CanManageTopics,
            },
            AdminJsonContext.Default.PromoteChatMemberRequest,
            AdminJsonContext.Default.ApiResponseBoolean,
            cancellationToken);
    }

    public Task<bool> LeaveChatAsync(BotChatId chatId, CancellationToken cancellationToken = default)
        => SendAsync("leaveChat", new ChatIdRequest(chatId), AdminJsonContext.Default.ChatIdRequest, AdminJsonContext.Default.ApiResponseBoolean, cancellationToken);

    public Task<bool> SetChatTitleAsync(BotChatId chatId, string title, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);

        return SendAsync("setChatTitle", new SetChatTitleRequest(chatId, title), AdminJsonContext.Default.SetChatTitleRequest, AdminJsonContext.Default.ApiResponseBoolean, cancellationToken);
    }

    public Task<bool> SetChatDescriptionAsync(BotChatId chatId, string? description = null, CancellationToken cancellationToken = default)
        => SendAsync(
            "setChatDescription",
            new SetChatDescriptionRequest(chatId) { Description = description },
            AdminJsonContext.Default.SetChatDescriptionRequest,
            AdminJsonContext.Default.ApiResponseBoolean,
            cancellationToken);

    public Task<BotChatInviteLink> CreateChatInviteLinkAsync(
        BotChatId chatId,
        string? name = null,
        int? expireDate = null,
        int? memberLimit = null,
        bool? createsJoinRequest = null,
        CancellationToken cancellationToken = default)
        => SendAsync(
            "createChatInviteLink",
            new CreateChatInviteLinkRequest(chatId)
            {
                Name = name,
                ExpireDate = expireDate,
                MemberLimit = memberLimit,
                CreatesJoinRequest = createsJoinRequest,
            },
            AdminJsonContext.Default.CreateChatInviteLinkRequest,
            AdminJsonContext.Default.ApiResponseBotChatInviteLink,
            cancellationToken);
}

/// <summary>A chat, with every field the runtime does not model kept in extension data.</summary>
public sealed record BotChatMember(string Status, BotUser User)
{
    public bool? IsAnonymous { get; init; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalData { get; set; }
}

/// <summary>Rights for <c>promoteChatMember</c>. Unset means "unchanged" on the server side.</summary>
public sealed record BotChatAdminRights
{
    public bool? IsAnonymous { get; init; }

    public bool? CanManageChat { get; init; }

    public bool? CanDeleteMessages { get; init; }

    public bool? CanManageVideoChats { get; init; }

    public bool? CanRestrictMembers { get; init; }

    public bool? CanPromoteMembers { get; init; }

    public bool? CanChangeInfo { get; init; }

    public bool? CanInviteUsers { get; init; }

    public bool? CanPostMessages { get; init; }

    public bool? CanEditMessages { get; init; }

    public bool? CanPinMessages { get; init; }

    public bool? CanManageTopics { get; init; }
}

/// <summary>Permissions for <c>restrictChatMember</c>.</summary>
public sealed record BotChatPermissions
{
    public bool? CanSendMessages { get; init; }

    public bool? CanSendAudios { get; init; }

    public bool? CanSendDocuments { get; init; }

    public bool? CanSendPhotos { get; init; }

    public bool? CanSendVideos { get; init; }

    public bool? CanSendVideoNotes { get; init; }

    public bool? CanSendVoiceNotes { get; init; }

    public bool? CanSendPolls { get; init; }

    public bool? CanSendOtherMessages { get; init; }

    public bool? CanAddWebPagePreviews { get; init; }

    public bool? CanReactToMessages { get; init; }

    public bool? CanChangeInfo { get; init; }

    public bool? CanInviteUsers { get; init; }

    public static BotChatPermissions Muted { get; } = new();
}

public sealed record BotChatInviteLink(string InviteLink, bool CreatesJoinRequest)
{
    public BotUser? Creator { get; init; }

    public bool? IsPrimary { get; init; }

    public bool? IsRevoked { get; init; }

    public string? Name { get; init; }

    public int? ExpireDate { get; init; }

    public int? MemberLimit { get; init; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalData { get; set; }
}

internal sealed record ChatIdRequest(BotChatId ChatId);

internal sealed record ChatMemberRequest(BotChatId ChatId, long UserId);

internal sealed record BanChatMemberRequest(BotChatId ChatId, long UserId)
{
    public int? UntilDate { get; init; }

    public bool? RevokeMessages { get; init; }
}

internal sealed record UnbanChatMemberRequest(BotChatId ChatId, long UserId)
{
    public bool? OnlyIfBanned { get; init; }
}

internal sealed record RestrictChatMemberRequest(BotChatId ChatId, long UserId, BotChatPermissions Permissions)
{
    public bool? UseIndependentChatPermissions { get; init; }

    public int? UntilDate { get; init; }
}

internal sealed record PromoteChatMemberRequest(BotChatId ChatId, long UserId)
{
    public bool? IsAnonymous { get; init; }

    public bool? CanManageChat { get; init; }

    public bool? CanDeleteMessages { get; init; }

    public bool? CanManageVideoChats { get; init; }

    public bool? CanRestrictMembers { get; init; }

    public bool? CanPromoteMembers { get; init; }

    public bool? CanChangeInfo { get; init; }

    public bool? CanInviteUsers { get; init; }

    public bool? CanPostMessages { get; init; }

    public bool? CanEditMessages { get; init; }

    public bool? CanPinMessages { get; init; }

    public bool? CanManageTopics { get; init; }
}

internal sealed record SetChatTitleRequest(BotChatId ChatId, string Title);

internal sealed record SetChatDescriptionRequest(BotChatId ChatId)
{
    public string? Description { get; init; }
}

internal sealed record CreateChatInviteLinkRequest(BotChatId ChatId)
{
    public string? Name { get; init; }

    public int? ExpireDate { get; init; }

    public int? MemberLimit { get; init; }

    public bool? CreatesJoinRequest { get; init; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ChatIdRequest))]
[JsonSerializable(typeof(ChatMemberRequest))]
[JsonSerializable(typeof(BanChatMemberRequest))]
[JsonSerializable(typeof(UnbanChatMemberRequest))]
[JsonSerializable(typeof(RestrictChatMemberRequest))]
[JsonSerializable(typeof(PromoteChatMemberRequest))]
[JsonSerializable(typeof(SetChatTitleRequest))]
[JsonSerializable(typeof(SetChatDescriptionRequest))]
[JsonSerializable(typeof(CreateChatInviteLinkRequest))]
[JsonSerializable(typeof(BotChatPermissions))]
[JsonSerializable(typeof(BotChatAdminRights))]
[JsonSerializable(typeof(BotChatMember))]
[JsonSerializable(typeof(BotChatInviteLink))]
[JsonSerializable(typeof(BotChat))]
[JsonSerializable(typeof(BotUser))]
[JsonSerializable(typeof(ApiResponse<bool>))]
[JsonSerializable(typeof(ApiResponse<int>))]
[JsonSerializable(typeof(ApiResponse<BotChat>))]
[JsonSerializable(typeof(ApiResponse<BotChatMember>))]
[JsonSerializable(typeof(ApiResponse<BotChatMember[]>))]
[JsonSerializable(typeof(ApiResponse<BotChatInviteLink>))]
internal sealed partial class AdminJsonContext : JsonSerializerContext;
