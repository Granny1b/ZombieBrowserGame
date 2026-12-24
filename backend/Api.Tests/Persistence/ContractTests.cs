using System.Reflection;
using System.Text.Json;
using Game.Api.GameServers;
using Game.Contracts.Accounts;
using Game.Contracts.Api;
using Game.Contracts.Characters;
using Game.Contracts.Common;
using Game.Contracts.GameServer;
using Game.Contracts.Items;
using Game.Contracts.Reports;
using Game.Contracts.Servers;
using Game.Contracts.Social;
using Game.Contracts.Stash;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Game.Api.Tests.Persistence;

/// <summary>
/// The messages of ADR 010 and of friends, party and moderation in the one form that Unity's JsonUtility, the API and shared/Contracts/README.md agree on. The JSON
/// names are written out here: renaming a field breaks a game server or client that is already out there.
/// </summary>
public sealed class ContractTests
{
    public static TheoryData<Type, string> Messages => new()
    {
        { typeof(ApiErrorResponse), "code error retryAfterSeconds" },
        { typeof(CredentialsRequest), "name password invite" },
        { typeof(RefreshRequest), "refreshToken" },
        { typeof(AuthResponse), "accountId name accessToken accessTokenExpiresAt refreshToken refreshTokenExpiresAt" },
        { typeof(CharacterDto), "id name createdAt deaths inWorld" },
        { typeof(CharacterStateDto), "x y z yaw healthCentiHp hasNeeds food water bleeding" },
        { typeof(CreateCharacterRequest), "name" },
        { typeof(CharacterListResponse), "characters selectedCharacterId maxCharacters" },
        { typeof(CharacterDetailsResponse), "character items" },
        { typeof(JoinTicketRequest), "serverId" },
        { typeof(JoinTicketResponse), "ticket expiresAt serverId contentVersion" },
        { typeof(StashResponse), "slots items" },
        { typeof(StashMoveRequest), "characterId itemId" },
        { typeof(StashMoveResponse), "item" },
        { typeof(ItemDto), "itemId definitionId container slot quantity durability loadedAmmoId loadedRounds attachments" },
        { typeof(ItemStateDto), "owner ownerId container slot quantity durability loadedAmmoId loadedRounds attachments" },
        { typeof(StartRunRequest), "serverId mapId build contentVersion" },
        { typeof(StartRunResponse), "runId reasons kinds" },
        { typeof(RedeemTicketRequest), "ticket requestId journalSeq" },
        {
            typeof(RedeemTicketResponse),
            "resumed accountId characterId characterName hasState state kitDue items stash stashSlots standing missions"
        },
        { typeof(ItemChangeDto), "itemId definitionId reason relatedId before after" },
        { typeof(JournalEntryDto), "kind item characterId state mission" },
        { typeof(JournalRequest), "firstSeq entries" },
        { typeof(JournalResponse), "lastSeq code error skippedStates reasons kinds" },
        { typeof(PlayerStandingDto), "accountId characterId role partyId mutedUntil bannedUntil apartFrom" },
        { typeof(RunPlayersResponse), "players" },
        { typeof(ModerationRequest), "actorAccountId targetAccountId action minutes reason" },
        { typeof(ModerationResponse), "targetAccountId mutedUntil bannedUntil" },
        { typeof(RunPublishRequest), "actorAccountId content" },
        { typeof(BanListRequest), "actorAccountId" },
        { typeof(BanDto), "accountId characterNames action until givenAt reason" },
        { typeof(BanListResponse), "bans more" },
        { typeof(FriendDto), "accountId characterName online inWorld" },
        { typeof(PartyMemberDto), "accountId characterName online inWorld ready" },
        { typeof(PartyDto), "id leaderAccountId members startNo startServerId called maxMembers" },
        { typeof(PartyInviteDto), "partyId fromName expiresAt" },
        { typeof(SocialResponse), "friends requests sent blocked party invites pollSeconds" },
        { typeof(SocialNameRequest), "characterName" },
        { typeof(SocialAccountRequest), "accountId accept" },
        { typeof(PartyAnswerRequest), "partyId accept" },
        { typeof(PartyReadyRequest), "ready" },
        { typeof(PartyStartRequest), "serverId" },
        { typeof(ServerListResponse), "servers" },
        { typeof(MissionProgressDto), "missionId started step openAgainAt" },
        { typeof(ReportRequest), "id text characterId serverId mapId x y z build contentHash device framesPerSecond log picture" },
        { typeof(ReportResponse), "id" },
        { typeof(ServerDto), "id name mapId players places" },
        { typeof(ServerStatusRequest), "players places zombies seconds ticksPerSecond tickP50Ms tickP99Ms tickMaxMs kilobytesInPerSecond kilobytesOutPerSecond memoryMb journalWaiting" },
    };

    [Theory]
    [MemberData(nameof(Messages))]
    public void Message_HasTheseJsonNames_AndOnlyTypesJsonUtilityKnows(Type type, string names)
    {
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(Activator.CreateInstance(type), type, HealthJson.ContractJson));

        Assert.Equal(names.Split(' '), json.RootElement.EnumerateObject().Select(p => p.Name));
        Assert.True(IsSerializable(type));
        Assert.Empty(type.GetProperties());
        Assert.All(type.GetFields(), field =>
        {
            var plain = field.FieldType.IsArray ? field.FieldType.GetElementType()! : field.FieldType;
            Assert.True(plain == typeof(string) || plain == typeof(int) || plain == typeof(long) || plain == typeof(float) || plain == typeof(bool)
                || (plain.Namespace!.StartsWith("Game.Contracts", StringComparison.Ordinal) && IsSerializable(plain)), field.Name);
        });
    }

    /// <summary>JsonUtility skips a nested class without [Serializable], without a word.</summary>
    private static bool IsSerializable(Type type) => type.IsDefined(typeof(SerializableAttribute), false);

    /// <summary>None is forgotten above.</summary>
    [Fact]
    public void Messages_AreAllOfThem()
    {
        var listed = Messages.Select(m => m.Data.Item1).ToHashSet();
        var all = typeof(ApiRoutes).Assembly.GetTypes().Where(t => t.IsPublic && IsSerializable(t) && !t.IsEnum
            && t.Namespace is not ("Game.Contracts.Health" or "Game.Contracts.Content"));
        Assert.Empty(all.Except(listed));
    }

    /// <summary>A wrong value would not fail anywhere: the API would refuse what the game sends.</summary>
    [Fact]
    public void Words_AreDifferentAndLowerCase()
    {
        foreach (var type in new[]
        {
            typeof(ApiErrorCodes), typeof(ItemOwners), typeof(ItemContainers), typeof(ItemReasons), typeof(JournalKinds),
            typeof(PlayerRoles), typeof(ModerationActions),
        })
        {
            var words = type.GetFields(BindingFlags.Public | BindingFlags.Static).Select(f => (string)f.GetRawConstantValue()!).ToList();
            Assert.Equal(words.Count, words.Distinct().Count());
            Assert.All(words, w => Assert.Matches("^[a-z_]+$", w));
        }
    }

    /// <summary>The words that a game already out there compares with, or that stand in the database.</summary>
    [Fact]
    public void Words_OfSocialAndModeration()
    {
        Assert.Equal(("player", "admin"), (PlayerRoles.Player, PlayerRoles.Admin));
        Assert.Equal(("mute", "ban"), (ModerationActions.Mute, ModerationActions.Ban));
        Assert.Equal(
            ["unknown_player", "blocked", "party_full", "not_leader", "not_ready", "not_allowed", "content_outdated"],
            new[]
            {
                ApiErrorCodes.UnknownPlayer, ApiErrorCodes.Blocked, ApiErrorCodes.PartyFull, ApiErrorCodes.NotLeader,
                ApiErrorCodes.NotReady, ApiErrorCodes.NotAllowed, ApiErrorCodes.ContentOutdated,
            });
    }

    /// <summary>The API and the game are updated one after the other, so both orders have to read the join answer.</summary>
    [Fact]
    public void JoinAnswer_IsReadWithAndWithoutStanding()
    {
        const string before = """{"resumed":false,"accountId":"a","characterId":"c","characterName":"Ann","stashSlots":200}""";
        var old = JsonSerializer.Deserialize<RedeemTicketResponse>(before, HealthJson.ContractJson)!;
        Assert.Equal(("c", 200), (old.characterId, old.stashSlots));
        Assert.Null(old.standing);

        const string standing =
            """{"accountId":"a","characterId":"c","role":"admin","partyId":"","mutedUntil":"","bannedUntil":""}""";
        var now = JsonSerializer.Deserialize<RedeemTicketResponse>(
            before[..^1] + ",\"standing\":" + standing + "}", HealthJson.ContractJson)!;
        Assert.Equal(("c", 200, PlayerRoles.Admin), (now.characterId, now.stashSlots, now.standing.role));
        Assert.Null(now.standing.apartFrom); // an API from before blocks counted in the game (ADR 042)
        Assert.Equal(standing[..^1] + ",\"apartFrom\":null}", JsonSerializer.Serialize(now.standing, HealthJson.ContractJson));
    }

    /// <summary>
    /// ADR 023 S8: a checkpoint and a join answer from before the needs are read as having none, never as starving, and a
    /// game server from before them reads the new answer (it ignores what it does not know).
    /// </summary>
    [Fact]
    public void State_IsReadWithAndWithoutNeeds()
    {
        const string before = """{"x":1,"y":2,"z":3,"yaw":4,"healthCentiHp":5000}""";
        var old = JsonSerializer.Deserialize<CharacterStateDto>(before, HealthJson.ContractJson)!;
        Assert.Equal((5000, false, 0, 0, false), (old.healthCentiHp, old.hasNeeds, old.food, old.water, old.bleeding));

        var now = new CharacterStateDto { x = 1, y = 2, z = 3, yaw = 4, healthCentiHp = 5000, hasNeeds = true, food = 250, water = 1000, bleeding = true };
        Assert.Equal(before[..^1] + ""","hasNeeds":true,"food":250,"water":1000,"bleeding":true}""",
            JsonSerializer.Serialize(now, HealthJson.ContractJson));
        Assert.Equal(1000, GameServerRules.FullNeeds);
    }

    [Theory]
    [InlineData(ApiRoutes.Social, "/api/social")]
    [InlineData(ApiRoutes.SocialFriendRequest, "/api/social/friends/request")]
    [InlineData(ApiRoutes.SocialFriendAnswer, "/api/social/friends/answer")]
    [InlineData(ApiRoutes.SocialFriendRemove, "/api/social/friends/remove")]
    [InlineData(ApiRoutes.SocialBlock, "/api/social/block")]
    [InlineData(ApiRoutes.SocialUnblock, "/api/social/unblock")]
    [InlineData(ApiRoutes.PartyInvite, "/api/party/invite")]
    [InlineData(ApiRoutes.PartyAnswer, "/api/party/answer")]
    [InlineData(ApiRoutes.PartyLeave, "/api/party/leave")]
    [InlineData(ApiRoutes.PartyKick, "/api/party/kick")]
    [InlineData(ApiRoutes.PartyLeader, "/api/party/leader")]
    [InlineData(ApiRoutes.PartyReady, "/api/party/ready")]
    [InlineData(ApiRoutes.PartyStart, "/api/party/start")]
    [InlineData(ApiRoutes.GameServerPlayers, "/api/gameserver/runs/{id}/players")]
    [InlineData(ApiRoutes.GameServerModeration, "/api/gameserver/runs/{id}/moderation")]
    [InlineData(ApiRoutes.GameServerBans, "/api/gameserver/runs/{id}/bans")]
    [InlineData(ApiRoutes.GameServerContentWeapons, "/api/gameserver/runs/{id}/content/weapons")]
    public void Routes_OfSocialAndModeration(string route, string path) => Assert.Equal(path, route);

    /// <summary>appsettings.json, infra/.env.example and the classes say the same.</summary>
    [Fact]
    public async Task Settings_Defaults()
    {
        await using var factory = new ApiFactory(new Dictionary<string, string?>());
        var options = factory.Services.GetRequiredService<IOptions<PersistenceOptions>>().Value;
        Assert.Equal((3, 200, 120), (options.CharactersPerAccount, options.StashSlots, options.ServerLostAfterSeconds));
        Assert.True(options.ServerLostAfterSeconds >= 4 * GameServerRules.HeartbeatSeconds);
    }
}
