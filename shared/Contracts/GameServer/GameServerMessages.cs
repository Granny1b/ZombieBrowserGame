using System;
using Game.Contracts.Characters;
using Game.Contracts.Items;

namespace Game.Contracts.GameServer
{
    /// <summary>Limits of the game-server routes (ADR 010 P4, P6).</summary>
    public static class GameServerRules
    {
        /// <summary>Most entries in one batch. Never split one inventory operation over two batches.</summary>
        public const int MaxJournalEntries = 2000;

        /// <summary>A server sends a batch at least this often, an empty one if nothing happened, or it counts as lost in the end.</summary>
        public const int HeartbeatSeconds = 15;

        /// <summary>Longest <see cref="ModerationRequest.reason"/>, in characters.</summary>
        public const int MaxReasonLength = 200;

        /// <summary>Most entries of <see cref="BanListResponse.bans"/>.</summary>
        public const int MaxBansListed = 100;

        /// <summary>
        /// Full food or water of <see cref="CharacterStateDto"/>, in per mille (ADR 023 S8): a new life starts with it. Not a
        /// tuning value: how fast they run out is the game server's to say.
        /// </summary>
        public const int FullNeeds = 1000;
    }

    /// <summary>Body of <c>POST</c> <see cref="Api.ApiRoutes.GameServerRuns"/>: a game server starts. Ends its previous run.</summary>
    [Serializable]
    public class StartRunRequest
    {
        /// <summary>The server's own id (<c>GAMESERVER_ID</c>): lower-case letters, digits, '-' and '_', at most 32.</summary>
        public string serverId;

        /// <summary>The map it runs. A saved position is only given back on the same map.</summary>
        public string mapId;

        /// <summary>The build it runs, for the records. May be empty.</summary>
        public string build;

        /// <summary>The published content it plays with (ADR 040); 0 = what the build has.</summary>
        public long contentVersion;
    }

    /// <summary>Answer of <c>POST</c> <see cref="Api.ApiRoutes.GameServerRuns"/> (201). The run's journal starts at number 1.</summary>
    [Serializable]
    public class StartRunResponse
    {
        /// <summary>The run id (UUID), part of the other routes.</summary>
        public string runId;

        /// <summary>
        /// The reasons of item changes this API accepts beyond the first ones (ADR 021 T6), such as
        /// <see cref="Items.ItemReasons.Trade"/>. An older API sends none: then the game server uses none of them.
        /// </summary>
        public string[] reasons;

        /// <summary>The same for <see cref="JournalKinds"/> beyond the first four, such as <see cref="JournalKinds.Mission"/>.</summary>
        public string[] kinds;
    }

    /// <summary>Body of <c>POST</c> <see cref="Api.ApiRoutes.GameServerJoins"/>: redeem a join ticket.</summary>
    [Serializable]
    public class RedeemTicketRequest
    {
        /// <summary>The ticket the client handed over.</summary>
        public string ticket;

        /// <summary>A random UUID the server makes per connecting client. The same one again gives the same answer.</summary>
        public string requestId;

        /// <summary>The number of the last journal entry the server has made, stored or not.</summary>
        public long journalSeq;
    }

    /// <summary>Answer of <c>POST</c> <see cref="Api.ApiRoutes.GameServerJoins"/>: the character, now in the hands of this run.</summary>
    [Serializable]
    public class RedeemTicketResponse
    {
        /// <summary>
        /// The character is still standing in this run's world (ADR 007 Q7): give the player that one and ignore the rest
        /// of this answer, except <see cref="standing"/>. If the server has no such character, an earlier answer never reached it: build the character from
        /// this answer as usual.
        /// </summary>
        public bool resumed;

        /// <summary>The account, owner of the stash.</summary>
        public string accountId;

        /// <summary>The character id, its <see cref="ItemStateDto.ownerId"/> in the journal.</summary>
        public string characterId;

        /// <summary>The name other players see.</summary>
        public string characterName;

        /// <summary>False: no usable saved state (new, died, or another map). Start at a spawn point with full health.</summary>
        public bool hasState;

        /// <summary>
        /// Where it was and how it was; only when <see cref="hasState"/>. Its needs come with <see cref="CharacterStateDto.hasNeeds"/>
        /// true, except from an API that is older than them, or when that older API wrote the last checkpoint (after a
        /// rollback): then a new life's (full, not bleeding).
        /// </summary>
        public CharacterStateDto state;

        /// <summary>A new life: give the starter kit, with reason <see cref="ItemReasons.StarterKit"/>.</summary>
        public bool kitDue;

        /// <summary>What it carries. Already stored: do not journal it.</summary>
        public ItemDto[] items;

        /// <summary>The account's stash, which this run may change as long as the character is here.</summary>
        public ItemDto[] stash;

        /// <summary>Slots of the stash. The server keeps to it.</summary>
        public int stashSlots;

        /// <summary>
        /// Role, party, mute and ban, also when <see cref="resumed"/>. An API that is older than this field leaves it out:
        /// null or with empty fields, see <see cref="PlayerStandingDto"/>.
        /// </summary>
        public PlayerStandingDto standing;

        /// <summary>Its missions (ADR 039). An older API sends none.</summary>
        public MissionProgressDto[] missions;
    }

    /// <summary>Values of <see cref="JournalEntryDto.kind"/>.</summary>
    public static class JournalKinds
    {
        /// <summary>An item changed: <see cref="JournalEntryDto.item"/>.</summary>
        public const string Item = "item";

        /// <summary>A checkpoint: <see cref="JournalEntryDto.characterId"/> and <see cref="JournalEntryDto.state"/>.</summary>
        public const string State = "state";

        /// <summary>The character died. Comes after its items went to the body, and before the next starter kit.</summary>
        public const string Died = "died";

        /// <summary>The character left the world. The last entry about it until it joins again.</summary>
        public const string Left = "left";

        /// <summary>
        /// A mission went on, ended or was given up (ADR 039): <see cref="JournalEntryDto.characterId"/> and
        /// <see cref="JournalEntryDto.mission"/>. Only for an API that lists it in <see cref="StartRunResponse.kinds"/>: an older
        /// one refuses the whole batch.
        /// </summary>
        public const string Mission = "mission";
    }

    /// <summary>How far one character is with one mission (ADR 039).</summary>
    [Serializable]
    public class MissionProgressDto
    {
        /// <summary>The mission's id text, never its number.</summary>
        public string missionId;

        /// <summary>False: not under way (finished or given up).</summary>
        public bool started;

        /// <summary>The step to do next, from 0; only when <see cref="started"/>.</summary>
        public int step;

        /// <summary>When it can be started again, ISO-8601 UTC; empty = now.</summary>
        public string openAgainAt;
    }

    /// <summary>One <c>ItemChange</c> of the game server's rules (ADR 007 I10).</summary>
    [Serializable]
    public class ItemChangeDto
    {
        /// <summary>The item's UUID.</summary>
        public string itemId;

        /// <summary>What it is; never changes.</summary>
        public string definitionId;

        /// <summary>One of <see cref="ItemReasons"/>.</summary>
        public string reason;

        /// <summary>The other item of a split, merge, load or unload; empty when there is none.</summary>
        public string relatedId;

        /// <summary>The item before; owner <see cref="ItemOwners.None"/> when the operation made it.</summary>
        public ItemStateDto before;

        /// <summary>The item after; owner <see cref="ItemOwners.None"/> when it no longer exists.</summary>
        public ItemStateDto after;
    }

    /// <summary>One thing that happened on a game server.</summary>
    [Serializable]
    public class JournalEntryDto
    {
        /// <summary>One of <see cref="JournalKinds"/>; says which fields below are used.</summary>
        public string kind;

        /// <summary><see cref="JournalKinds.Item"/> only.</summary>
        public ItemChangeDto item;

        /// <summary>The character of the other kinds.</summary>
        public string characterId;

        /// <summary><see cref="JournalKinds.State"/> only.</summary>
        public CharacterStateDto state;

        /// <summary><see cref="JournalKinds.Mission"/> only.</summary>
        public MissionProgressDto mission;
    }

    /// <summary>
    /// Body of <c>POST</c> <see cref="Api.ApiRoutes.GameServerJournal"/>: what happened, in order. The entries are numbered
    /// without gaps from <see cref="firstSeq"/>. Empty = "still here".
    /// </summary>
    [Serializable]
    public class JournalRequest
    {
        /// <summary>Number of the first entry; the first one of a run is 1. With no entries: the number the next one will get.</summary>
        public long firstSeq;

        /// <summary>The entries. Whole operations only.</summary>
        public JournalEntryDto[] entries;
    }

    /// <summary>Answer of <c>POST</c> <see cref="Api.ApiRoutes.GameServerJournal"/>, also when the batch was refused.</summary>
    [Serializable]
    public class JournalResponse
    {
        /// <summary>The last entry that is stored. Drop everything up to it and go on after it.</summary>
        public long lastSeq;

        /// <summary>Refused: one of <see cref="Common.ApiErrorCodes"/>; empty when fine.</summary>
        public string code;

        /// <summary>Refused: why, for the log.</summary>
        public string error;

        /// <summary>Checkpoints that were skipped because their numbers made no sense.</summary>
        public int skippedStates;

        /// <summary>
        /// The same list as <see cref="StartRunResponse.reasons"/>, in every answer (ADR 021 T6): a game server whose API was
        /// rolled back stops using a reason after its next batch. An older API sends none: then the game server uses none.
        /// </summary>
        public string[] reasons;

        /// <summary>The same list as <see cref="StartRunResponse.kinds"/>, in every answer.</summary>
        public string[] kinds;
    }
}
