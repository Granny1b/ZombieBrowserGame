using Game.Api.Data;
using Game.Contracts.Characters;
using Game.Contracts.GameServer;
using Game.Contracts.Items;

namespace Game.Api.GameServers;

/// <summary>
/// Plays the entries of one batch on what is stored, in memory, and checks every one (ADR 010 P6). Knows no database: the
/// caller loads what the batch names, and writes the result only when nothing was wrong.
/// </summary>
internal sealed class JournalReplay
{
    /// <summary>Reasons that only move things about. Together they may neither create nor destroy anything.</summary>
    private static readonly HashSet<string> Balanced =
    [
        ItemReasons.Pickup, ItemReasons.Drop, ItemReasons.Move, ItemReasons.Split, ItemReasons.Loaded, ItemReasons.Unloaded,
        ItemReasons.Death, ItemReasons.Trade, ItemReasons.Fit, ItemReasons.Unfit,
    ];

    private readonly Guid _runId;
    private readonly DateTimeOffset _now;
    private readonly HashSet<Guid> _usedIds;
    private readonly Dictionary<string, long> _books = [];

    /// <summary>Every entry with the reason <see cref="ItemReasons.Trade"/>, also tidying, by number (ADR 021 T6).</summary>
    private readonly SortedSet<long> _tradeSeqs = [];

    /// <summary>The items that changed hands in a trade.</summary>
    private readonly List<Traded> _traded = [];

    /// <param name="runId">The run that sends the batch.</param>
    /// <param name="now">For the audit rows.</param>
    /// <param name="sessions">Every open session of the run, with its character.</param>
    /// <param name="stored">Every stored item the batch names, and all items of the characters and stashes it names.</param>
    /// <param name="usedIds">Ids the batch names that had an item once, which no longer exists.</param>
    public JournalReplay(
        Guid runId, DateTimeOffset now, IEnumerable<(WorldSession Session, Character Character)> sessions,
        IEnumerable<ItemInstance> stored, IEnumerable<Guid> usedIds)
    {
        _runId = runId;
        _now = now;
        _usedIds = [.. usedIds];
        Characters = sessions.ToDictionary(s => s.Character.Id, s => new Visitor(s.Session.AccountId, s.Character.KitDue));
        Items = stored.ToDictionary(i => i.Id, i => new Tracked(i.DefinitionId, ItemValue.Of(i, runId), isStored: true));
    }

    /// <summary>The items after the batch.</summary>
    public Dictionary<Guid, Tracked> Items { get; }

    /// <summary>The characters in this run's world, with what the batch said about them.</summary>
    public Dictionary<Guid, Visitor> Characters { get; }

    public List<ItemAuditEntry> Audit { get; } = [];

    /// <summary>Checkpoints and missions that were left out because they made no sense.</summary>
    public int SkippedStates { get; private set; }

    /// <summary>The next entry. Null = fine, else what is wrong.</summary>
    public string? Apply(JournalEntry entry, long seq)
    {
        if (entry.Item is { } item)
        {
            return ApplyItem(item, seq);
        }

        var here = Here(entry.CharacterId);
        if (entry.Kind == JournalKinds.Mission)
        {
            if (here is null || entry.Mission is not { } mission)
            {
                SkippedStates++; // the step is lost; stopping the server would cost everybody more (ADR 039)
            }
            else
            {
                here.Missions[mission.MissionId] = mission;
            }

            return null;
        }

        if (here is not { } visitor)
        {
            return $"character {entry.CharacterId} is not in this run's world";
        }

        switch (entry.Kind)
        {
            case JournalKinds.State:
                if (IsSane(entry.State))
                {
                    visitor.State = entry.State;
                }
                else
                {
                    SkippedStates++;
                }

                return null;

            case JournalKinds.Died:
                if (Items.Values.Any(i => i.Now is { Owner: ItemOwners.Character } now && now.OwnerId == entry.CharacterId))
                {
                    return $"character {entry.CharacterId} died but still owns items";
                }

                visitor.State = null;
                visitor.Deaths++;
                visitor.KitDue = true;
                visitor.KitSeq = null;
                return null;

            default:
                visitor.Left = true;
                return null;
        }
    }

    /// <summary>After the last entry: do the books balance, is every slot used once, and is no trade half done?</summary>
    public string? Finish()
    {
        if (CheckRings() is { } broken)
        {
            return broken;
        }

        foreach (var (definition, units) in _books)
        {
            if (units != 0)
            {
                return $"{definition}: {units:+#;-#} units from nowhere (or an operation was split over two batches)";
            }
        }

        var slots = new HashSet<(string, Guid, string?, int)>();
        foreach (var (id, item) in Items)
        {
            if (item.Now is { } now && now.Owner != ItemOwners.World && !slots.Add((now.Owner, now.OwnerId, now.Container, now.Slot)))
            {
                return $"item {id} shares its slot with another one";
            }
        }

        return null;
    }

    /// <summary>
    /// Each traded item names another one of the same trade, between the same two characters (ADR 021 T3, T6). A trade is
    /// one operation, so its entries follow each other: an item named outside that run is half a trade.
    /// </summary>
    private string? CheckRings()
    {
        // The same item can change hands twice in one batch (and back): keep every entry of it.
        var byId = new Dictionary<Guid, List<Traded>>();
        foreach (var traded in _traded)
        {
            if (!byId.TryGetValue(traded.ItemId, out var list))
            {
                byId[traded.ItemId] = list = [];
            }

            list.Add(traded);
        }

        foreach (var traded in _traded)
        {
            if (!ClosesRing(traded, byId))
            {
                return $"item {traded.ItemId} was traded, but {traded.Related?.ToString() ?? "nothing"} did not change hands with it: half a trade";
            }
        }

        return null;
    }

    /// <summary>
    /// Following the names from this entry comes back to it, every step between the same two characters in one unbroken
    /// run of trade entries. Naming an item of a neighbouring trade never closes the ring. Every way is tried, so a real
    /// trade is never refused because its item also changed hands in another trade of the batch.
    /// </summary>
    private bool ClosesRing(Traded start, Dictionary<Guid, List<Traded>> byId)
    {
        var seen = new HashSet<long>();
        var open = new Stack<Traded>();
        open.Push(start);
        while (open.Count > 0)
        {
            var at = open.Pop();
            if (at.Related is not { } next || !byId.TryGetValue(next, out var candidates))
            {
                continue;
            }

            foreach (var other in candidates)
            {
                if (other.Pair != start.Pair || !InOneRun(at.Seq, other.Seq))
                {
                    continue;
                }

                if (other.Seq == start.Seq)
                {
                    return true;
                }

                if (seen.Add(other.Seq))
                {
                    open.Push(other);
                }
            }
        }

        return false;
    }

    private bool InOneRun(long a, long b)
    {
        for (var seq = Math.Min(a, b); seq <= Math.Max(a, b); seq++)
        {
            if (!_tradeSeqs.Contains(seq))
            {
                return false;
            }
        }

        return true;
    }

    private Visitor? Here(Guid character) =>
        Characters.TryGetValue(character, out var visitor) && !visitor.Left ? visitor : null;

    private string? ApplyItem(ItemEntry entry, long seq)
    {
        var known = Items.GetValueOrDefault(entry.ItemId);
        entry = WithKnownParts(entry, known?.Now);
        if (CheckAgainstStored(entry, known) is { } wrong)
        {
            return $"item {entry.ItemId}: {wrong}";
        }

        if ((CheckOwners(entry) ?? CheckReason(entry, seq)) is { } refused)
        {
            return $"item {entry.ItemId}, {entry.DefinitionId}: {refused}";
        }

        if (entry.Reason == ItemReasons.Trade)
        {
            _tradeSeqs.Add(seq);
            if (entry.Before!.OwnerId != entry.After!.OwnerId)
            {
                var (a, b) = (entry.Before.OwnerId, entry.After.OwnerId);
                _traded.Add(new Traded(seq, entry.ItemId, entry.RelatedId, a.CompareTo(b) < 0 ? (a, b) : (b, a)));
            }
        }

        if (Balanced.Contains(entry.Reason))
        {
            Count(entry.DefinitionId, entry.Before, -1);
            Count(entry.DefinitionId, entry.After, 1);
        }

        if (known?.Now is null)
        {
            // Loot that no character had yet stays in the world, changed or not: nothing to store (ADR 010 P6). What a
            // player put there as a new item, the dropped half of a stack, is stored.
            var stays = entry.After is null or { Owner: ItemOwners.World };
            if (stays && (entry.Before is not null || entry.Reason == ItemReasons.LootSpawn))
            {
                return null;
            }

            Items[entry.ItemId] = known = new Tracked(entry.DefinitionId, null, isStored: false);
            AddAudit(entry, seq, first: true);
        }
        else if (entry.Before is null || entry.After is null
                 || !entry.Before.SameOwner(entry.After) || !entry.Before.SameAmounts(entry.After))
        {
            AddAudit(entry, seq, first: false);
        }

        known.Now = entry.After;
        if (entry.After is null)
        {
            _usedIds.Add(entry.ItemId);
        }

        return null;
    }

    /// <summary>
    /// A game server from before the parts (ADR 034) does not mention them: they stay as they are stored, so it loses none.
    /// Their order means nothing: it follows the places, which the content may change. The same parts are written as they are
    /// stored, so that everything after this can compare the text.
    /// </summary>
    private static ItemEntry WithKnownParts(ItemEntry entry, ItemValue? stored)
    {
        var before = WithTextOf(entry.Before, stored?.Attachments);
        return entry with { Before = before, After = WithTextOf(entry.After, before?.Attachments) };
    }

    private static ItemValue? WithTextOf(ItemValue? value, string? known) =>
        value is not null && (value.Attachments is null || SameParts(value.Attachments, known ?? ""))
            ? value with { Attachments = known ?? "" }
            : value;

    /// <summary>No part is there twice (<see cref="JournalEntry.Parse"/>).</summary>
    private static bool SameParts(string one, string other) =>
        one == other || (one.Length == other.Length && one.Split(',').ToHashSet().SetEquals(other.Split(',')));

    /// <summary>Is the item now what the entry says it was before?</summary>
    private string? CheckAgainstStored(ItemEntry entry, Tracked? known)
    {
        if (entry.Before is null && entry.After is null)
        {
            return "it exists neither before nor after";
        }

        if (known is { Now: { } now })
        {
            return known.DefinitionId != entry.DefinitionId ? $"it is a {known.DefinitionId}"
                : entry.Before is null ? "it exists already"
                : entry.Before != now ? $"it was {now}, not {entry.Before}"
                : null;
        }

        if (_usedIds.Contains(entry.ItemId))
        {
            return "its id belonged to an item that no longer exists";
        }

        return entry.Before is null or { Owner: ItemOwners.World } ? null : "it is not stored, so no character or stash can have it";
    }

    /// <summary>Only what is in this run's hands, and nothing from one player straight to another.</summary>
    private string? CheckOwners(ItemEntry entry)
    {
        var before = AccountOf(entry.Before, out var foreign);
        if (foreign)
        {
            return "its owner is not in this run's world";
        }

        var after = AccountOf(entry.After, out foreign);
        if (foreign)
        {
            return "its new owner is not in this run's world";
        }

        if (entry.Reason == ItemReasons.Trade)
        {
            return IsTraded(entry.Before, entry.After) ? null : "a trade goes only from one character's backpack to another's, unchanged";
        }

        return before is not null && after is not null && (before != after || OtherCharacter(entry))
            ? "it went straight from one player to another"
            : null;
    }

    /// <summary>
    /// The only reason by which an item goes straight from one player to another (ADR 021 T6): between two characters of
    /// this run, from backpack to backpack, every amount the same. Or the tidying of one backpack that every operation may do.
    /// </summary>
    private static bool IsTraded(ItemValue? before, ItemValue? after) =>
        before is { Owner: ItemOwners.Character, Container: ItemContainers.Backpack }
        && after is { Owner: ItemOwners.Character, Container: ItemContainers.Backpack }
        && before.SameAmounts(after) && (before.OwnerId != after.OwnerId || before.Slot != after.Slot);

    private static bool OtherCharacter(ItemEntry entry) =>
        entry.Before!.Owner == entry.After!.Owner && entry.Before.OwnerId != entry.After.OwnerId;

    /// <summary>The account behind an owner; null for the world and for nothing.</summary>
    private Guid? AccountOf(ItemValue? value, out bool foreign)
    {
        foreign = false;
        switch (value?.Owner)
        {
            case ItemOwners.Character:
                var visitor = Here(value.OwnerId);
                foreign = visitor is null;
                return visitor?.AccountId;

            case ItemOwners.Stash:
                foreign = !Characters.Values.Any(c => !c.Left && c.AccountId == value.OwnerId);
                return value.OwnerId;

            default:
                return null;
        }
    }

    /// <summary>Does the reason allow what happened?</summary>
    private string? CheckReason(ItemEntry entry, long seq)
    {
        var (before, after) = (entry.Before, entry.After);

        // Any operation also tidies the backpack when it has too many slots for what is worn now: an item above the limit
        // moves to a free slot, under the reason of that operation, and it can be the very item that was used.
        if (before is { Container: ItemContainers.Backpack } && after is { Container: ItemContainers.Backpack }
            && before.SameOwner(after) && before.Slot != after.Slot)
        {
            after = after with { Slot = before.Slot };
            if (after == before)
            {
                KeepKitOpen(before.OwnerId, seq);
                return null;
            }
        }

        // Parts go on and come off one at a time, and only for these two reasons.
        var isParts = entry.Reason is ItemReasons.Fit or ItemReasons.Unfit;
        if (!isParts && before is not null && after is not null && before.Attachments != after.Attachments)
        {
            return "its parts changed, but nothing was fitted or taken off";
        }

        var ok = entry.Reason switch
        {
            ItemReasons.LootSpawn => after is { Owner: ItemOwners.World }
                && (before is null || (before.Owner == ItemOwners.World && after.Quantity > before.Quantity
                    && after with { Quantity = before.Quantity } == before)),
            ItemReasons.StarterKit => before is null && after is { Owner: ItemOwners.Character } && TakeKit(after.OwnerId, seq),
            ItemReasons.Death => before is { Owner: ItemOwners.Character } && after is { Owner: ItemOwners.World },
            ItemReasons.Expired => before is { Owner: ItemOwners.World } && after is null,
            ItemReasons.Fired => before is not null && after is not null && after.Rounds < before.Rounds
                && after with { Rounds = before.Rounds, Ammo = before.Ammo } == before
                && (after.Rounds == 0 || after.Ammo == before.Ammo),
            ItemReasons.Used => before is not null
                && (after is null || (after.Quantity < before.Quantity && after with { Quantity = before.Quantity } == before)),
            ItemReasons.Trade => IsTraded(before, after) && before!.OwnerId != after!.OwnerId,
            ItemReasons.Worn => before is not null && after is not null && after.Durability < before.Durability
                && after with { Durability = before.Durability } == before,
            // Only on what somebody has. A part that has no room any more when a stored weapon is put right falls to the ground.
            ItemReasons.Fit or ItemReasons.Unfit => before is not { Owner: ItemOwners.World }
                && (after is not { Owner: ItemOwners.World } || (before is null && entry.Reason == ItemReasons.Unfit)),
            _ => Balanced.Contains(entry.Reason),
        };
        return ok ? null : "the reason does not allow this change";
    }

    /// <summary>A kit is several entries in a row, once per life.</summary>
    private bool TakeKit(Guid character, long seq)
    {
        var visitor = Characters[character];
        if (!visitor.KitDue && visitor.KitSeq != seq - 1)
        {
            return false;
        }

        visitor.KitDue = false;
        visitor.KitSeq = seq;
        return true;
    }

    /// <summary>Tidying in the middle of a kit does not end it.</summary>
    private void KeepKitOpen(Guid character, long seq)
    {
        var visitor = Characters[character];
        if (visitor.KitSeq == seq - 1)
        {
            visitor.KitSeq = seq;
        }
    }

    /// <summary>
    /// Wear counts as well: armor must not come out of a move as new. So do the parts on a weapon, each as one unit of its own
    /// item: what is fitted is used up, and what comes off is that part again (ADR 034).
    /// </summary>
    private void Count(string definition, ItemValue? value, int sign)
    {
        if (value is null)
        {
            return;
        }

        Add(definition, sign * (long)value.Quantity);
        if (value.Durability > 0)
        {
            Add(definition + " (durability)", sign * (long)value.Durability);
        }

        if (value.Rounds > 0)
        {
            Add(value.Ammo!, sign * (long)value.Rounds);
        }

        foreach (var part in (value.Attachments ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            Add(part, sign);
        }
    }

    private void Add(string what, long units) => _books[what] = _books.GetValueOrDefault(what) + units;

    private void AddAudit(ItemEntry entry, long seq, bool first)
    {
        var (before, after) = (entry.Before, entry.After);
        Audit.Add(new ItemAuditEntry
        {
            ItemId = entry.ItemId,
            DefinitionId = entry.DefinitionId,
            Reason = entry.Reason,
            RelatedId = entry.RelatedId,
            FromOwner = before?.Owner ?? ItemOwners.None,
            FromId = IdOf(before),
            ToOwner = after?.Owner ?? ItemOwners.None,
            ToId = IdOf(after),
            QuantityBefore = before?.Quantity ?? 0,
            QuantityAfter = after?.Quantity ?? 0,
            DurabilityBefore = before?.Durability ?? 0,
            DurabilityAfter = after?.Durability ?? 0,
            LoadedAmmoBefore = before?.Ammo,
            LoadedAmmoAfter = after?.Ammo,
            LoadedRoundsBefore = before?.Rounds ?? 0,
            LoadedRoundsAfter = after?.Rounds ?? 0,
            AttachmentsBefore = PartsOf(before),
            AttachmentsAfter = PartsOf(after),
            First = first,
            RunId = _runId,
            JournalSeq = seq,
            At = _now,
        });
    }

    private static string? PartsOf(ItemValue? value) => string.IsNullOrEmpty(value?.Attachments) ? null : value.Attachments;

    private Guid? IdOf(ItemValue? value) =>
        value is null ? null : value.Owner == ItemOwners.World ? _runId : value.OwnerId;

    /// <summary>Food and water are only looked at when they are there: an older game server sends none (ADR 023 S8).</summary>
    private static bool IsSane(CharacterStateDto? state)
    {
        const float maxMetres = 1_000_000f;
        return state is not null && float.IsFinite(state.yaw) && state.healthCentiHp is > 0 and <= 1_000_000
            && Math.Abs(state.x) <= maxMetres && Math.Abs(state.y) <= maxMetres && Math.Abs(state.z) <= maxMetres
            && (!state.hasNeeds || (state.food is >= 0 and <= GameServerRules.FullNeeds && state.water is >= 0 and <= GameServerRules.FullNeeds));
    }

    /// <summary>One item during the batch.</summary>
    internal sealed class Tracked(string definitionId, ItemValue? now, bool isStored)
    {
        public string DefinitionId { get; } = definitionId;

        /// <summary>It had a row before the batch.</summary>
        public bool IsStored { get; } = isStored;

        /// <summary>Null = it no longer exists.</summary>
        public ItemValue? Now { get; set; } = now;
    }

    /// <summary>An item that changed hands in a trade, and the one it names.</summary>
    private sealed record Traded(long Seq, Guid ItemId, Guid? Related, (Guid, Guid) Pair);

    /// <summary>One character during the batch.</summary>
    internal sealed class Visitor(Guid accountId, bool kitDue)
    {
        public Guid AccountId { get; } = accountId;

        public bool KitDue { get; set; } = kitDue;

        /// <summary>The last entry of the kit it got in this batch.</summary>
        public long? KitSeq { get; set; }

        public int Deaths { get; set; }

        /// <summary>The last checkpoint since the batch began or the character died.</summary>
        public CharacterStateDto? State { get; set; }

        /// <summary>What the batch said last about each mission, by its id. A death changes nothing about them.</summary>
        public Dictionary<string, MissionEntry> Missions { get; } = [];

        public bool Left { get; set; }
    }
}
