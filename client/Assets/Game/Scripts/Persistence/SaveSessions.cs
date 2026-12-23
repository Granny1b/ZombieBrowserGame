using System;
using System.Collections.Generic;
using Game.Contracts.Common;
using Game.Contracts.GameServer;
using Game.Contracts.Items;
using Game.Inventory;
using Game.Inventory.Server;

namespace Game.Persistence
{
    /// <summary>Where a character stands and how it is.</summary>
    public readonly struct CharacterPlace
    {
        public readonly float X;
        public readonly float Y;
        public readonly float Z;
        public readonly float Yaw;
        public readonly int HealthCentiHp;

        /// <summary>
        /// <see cref="Needs"/> are known (ADR 023 S8). False from an API or a survival feature that has none: then they are
        /// not saved, and the API keeps what it has.
        /// </summary>
        public readonly bool HasNeeds;

        /// <summary>Food, water and bleeding; only with <see cref="HasNeeds"/>.</summary>
        public readonly CharacterNeeds Needs;

        public CharacterPlace(float x, float y, float z, float yaw, int healthCentiHp)
        {
            X = x;
            Y = y;
            Z = z;
            Yaw = yaw;
            HealthCentiHp = healthCentiHp;
            HasNeeds = false;
            Needs = default;
        }

        /// <param name="needs">Null: not known.</param>
        public CharacterPlace(float x, float y, float z, float yaw, int healthCentiHp, CharacterNeeds? needs)
            : this(x, y, z, yaw, healthCentiHp)
        {
            HasNeeds = needs.HasValue;
            Needs = needs.GetValueOrDefault();
        }

        /// <summary>The needs, or null when they are not known.</summary>
        public CharacterNeeds? NeedsOrNull => HasNeeds ? Needs : (CharacterNeeds?)null;
    }

    /// <summary>One client that wants in. An object, not a client id: those are used again.</summary>
    public sealed class JoinAttempt
    {
        /// <param name="page">The same for every connection of one browser tab or program.</param>
        /// <param name="automatic">It comes back by itself; nobody pressed Play.</param>
        public JoinAttempt(int clientId, ulong page = 0, bool automatic = false)
        {
            ClientId = clientId;
            Page = page;
            IsAutomatic = automatic;
        }

        public int ClientId { get; }

        public ulong Page { get; }

        public bool IsAutomatic { get; }

        /// <summary>The client has gone or was told to go: its answer only opens a session, which then ends again.</summary>
        public bool GaveUp { get; set; }
    }

    /// <summary>A character that the API gave into the hands of this run (ADR 011 S5).</summary>
    public sealed class CharacterSession
    {
        internal CharacterSession(Guid character, RedeemTicketResponse answer)
        {
            Character = character;
            Name = answer.characterName;
            Account = Guid.TryParse(answer.accountId, out var account) ? account : Guid.Empty;
            Standing = answer.standing;
            Stash = answer.stash;
            StashSlots = answer.stashSlots;
            Items = answer.items;
            KitDue = answer.kitDue;
            if (answer.hasState && answer.state != null)
            {
                var state = answer.state;
                Place = new CharacterPlace(state.x, state.y, state.z, state.yaw, state.healthCentiHp,
                    state.hasNeeds ? new CharacterNeeds(state.food, state.water, state.bleeding) : (CharacterNeeds?)null);
            }
        }

        public Guid Character { get; }

        public string Name { get; }

        public Guid Account { get; }

        /// <summary>Role, party, mute and ban as the API said with the last ticket. Null from an API that does not know them.</summary>
        public PlayerStandingDto Standing { get; internal set; }

        /// <summary>How many slots the stash may use today.</summary>
        public int StashSlots { get; }

        /// <summary>What is in the stash but could not come into the world (ADR 020 Z3).</summary>
        public IReadOnlyList<HeldBackItem> HeldBack { get; internal set; } = Array.Empty<HeldBackItem>();

        /// <summary>Who plays it; null = nobody any more.</summary>
        public JoinAttempt Client { get; internal set; }

        /// <summary>Its items are in the <see cref="InventoryWorld"/>.</summary>
        public bool IsLoaded { get; internal set; }

        /// <summary>Its player object in the world, alive or dead; null = none.</summary>
        public object Body { get; internal set; }

        /// <summary>A new life begins: it gets the starter kit.</summary>
        public bool KitDue { get; internal set; }

        /// <summary>
        /// Where the next object stands, and how it is. Null: a spawn point, with full health, food and water, not bleeding.
        /// </summary>
        public CharacterPlace? Place { get; internal set; }

        internal MissionProgressDto[] Missions { get; set; }

        /// <summary>
        /// Its missions as the API had them when it came (ADR 039), once: after that this server knows better. Null then, and
        /// from an API that does not keep missions.
        /// </summary>
        public MissionProgressDto[] TakeMissions()
        {
            var missions = Missions;
            Missions = null;
            return missions;
        }

        internal ItemDto[] Items { get; set; }

        internal ItemDto[] Stash { get; set; }

        internal double NextCheckpoint { get; set; }
    }

    /// <summary>
    /// Which saved characters are in this world and who plays them (ADR 011 S5). A character has one session, from the redeemed
    /// ticket to its <c>left</c>, however often its player drops out, comes back or takes it over from another window.
    /// </summary>
    public sealed class SaveSessions
    {
        public const double CheckpointSeconds = 60d;

        private readonly SaveLink _link;
        private readonly InventoryWorld _world;
        private readonly Dictionary<Guid, CharacterSession> _sessions = new Dictionary<Guid, CharacterSession>();
        private readonly List<CharacterSession> _ending = new List<CharacterSession>();
        private double _now;

        public SaveSessions(SaveLink link, InventoryWorld world)
        {
            _link = link;
            _world = world;
        }

        public IReadOnlyCollection<CharacterSession> All => _sessions.Values;

        /// <summary>Another client took this one's character over.</summary>
        public event Action<JoinAttempt> TakenOver;

        /// <summary>Its items leave the world right after this.</summary>
        public event Action<CharacterSession> Unloading;

        /// <summary>For the operator.</summary>
        public event Action<string> Problem;

        // ------------------------------------------------------------------ clients

        /// <summary>
        /// Redeems the ticket of a client. <paramref name="answer"/> gets the session, or null and the reason: an
        /// <see cref="ApiErrorCodes"/> value, <see cref="UnknownItems"/> or <see cref="PlayedElsewhere"/>. Nobody is asked when the client gave up.
        /// </summary>
        public void Join(JoinAttempt client, string ticket, Action<CharacterSession, string> answer) =>
            _link.Redeem(ticket, Guid.NewGuid(), redeemed =>
            {
                var session = OnRedeemed(client, redeemed, out var code);
                if (!client.GaveUp)
                {
                    answer(session, code);
                }
            }, () => !client.GaveUp);

        /// <summary>This build does not know something the character owns.</summary>
        public const string UnknownItems = "unknown_items";

        /// <summary>
        /// Somebody plays it from another window, and this one only came back by itself: a forgotten tab must not take the
        /// character from the one in use.
        /// </summary>
        public const string PlayedElsewhere = "played_elsewhere";

        private CharacterSession OnRedeemed(JoinAttempt client, ApiAnswer<RedeemTicketResponse> redeemed, out string code)
        {
            code = redeemed.Code;
            if (!redeemed.Ok)
            {
                return null;
            }

            var answer = redeemed.Value;
            if (!Guid.TryParse(answer.characterId, out var character))
            {
                code = ApiErrorCodes.TicketRefused;
                return null;
            }

            // Still here, or an earlier answer opened it: what we have is newer than the API's.
            if (!_sessions.TryGetValue(character, out var session))
            {
                session = new CharacterSession(character, answer)
                {
                    Missions = _link.KnowsKind(JournalKinds.Mission) ? answer.missions ?? Array.Empty<MissionProgressDto>() : null,
                };
                _sessions.Add(character, session);
            }

            session.Standing = answer.standing; // this is the API's to say, also about one that is here already

            if (client.GaveUp)
            {
                return null; // nobody plays it: the session ends by itself when that is so
            }

            if (session.Client != null && client.IsAutomatic && session.Client.Page != client.Page)
            {
                code = PlayedElsewhere;
                return null;
            }

            if (!session.IsLoaded && !TryLoad(session))
            {
                code = UnknownItems;
                return null;
            }

            if (session.Client != null && session.Client != client)
            {
                var old = session.Client;
                session.Client = client;
                TakenOver?.Invoke(old);
            }

            session.Client = client;
            return session;
        }

        /// <summary>Null when this client plays no saved character.</summary>
        public CharacterSession Of(JoinAttempt client)
        {
            foreach (var session in _sessions.Values)
            {
                if (session.Client == client && client != null)
                {
                    return session;
                }
            }

            return null;
        }

        /// <summary>The character is in this run's hands: the journal may speak of it.</summary>
        public bool IsHere(Guid character) => _sessions.ContainsKey(character);

        /// <summary>The client disconnected, or is made to. Its character stays until its body goes.</summary>
        public void ClientGone(JoinAttempt client)
        {
            if (client == null)
            {
                return;
            }

            client.GaveUp = true;
            if (Of(client) is { } session)
            {
                session.Client = null;
            }
        }

        // ------------------------------------------------------------------ bodies

        private bool TryLoad(CharacterSession session)
        {
            var items = new List<StoredItem>();
            if (!JournalEntries.TryRead(session.Items, _world.Catalog, items, out var problem))
            {
                Problem?.Invoke($"character {session.Character} cannot be loaded: {problem}");
                return false;
            }

            try
            {
                _world.LoadCharacter(session.Character, items);
            }
            catch (ArgumentException wrong)
            {
                Problem?.Invoke($"character {session.Character} cannot be loaded: {wrong.Message}");
                return false;
            }

            if (!TryLoadStash(session, out problem))
            {
                _world.UnloadCharacter(session.Character);
                Problem?.Invoke($"character {session.Character} cannot be loaded: {problem}");
                return false;
            }

            session.IsLoaded = true;
            session.Items = null;
            session.Stash = null;
            return true;
        }

        /// <summary>No item in it can keep the character out, only a stash that is here already: that would be a second copy.</summary>
        private bool TryLoadStash(CharacterSession session, out string problem)
        {
            problem = null;
            if (session.Account == Guid.Empty)
            {
                Problem?.Invoke($"character {session.Character} came without an account: it has no stash here");
                return true;
            }

            var items = new List<StoredItem>();
            var heldBack = new List<HeldBackItem>();
            JournalEntries.ReadStash(session.Stash, _world.Catalog, items, heldBack);
            try
            {
                _world.LoadStash(session.Character, session.Account, session.StashSlots, items, heldBack);
            }
            catch (ArgumentException wrong)
            {
                problem = wrong.Message;
                return false;
            }

            session.HeldBack = heldBack;
            if (heldBack.Count > 0)
            {
                Problem?.Invoke($"{heldBack.Count} things in the stash of account {session.Account} stay with the API: {string.Join("; ", heldBack)}");
            }

            return true;
        }

        /// <summary>
        /// The character gets a player object. Returns what had to be put right on its items (<see cref="InventoryWorld.Repair"/>).
        /// Give the kit next when <see cref="CharacterSession.KitDue"/>, then call <see cref="KitGiven"/>.
        /// </summary>
        public List<InventoryResult> Enter(CharacterSession session, object body)
        {
            if (session.Body != null || !session.IsLoaded || !_sessions.ContainsKey(session.Character))
            {
                throw new InvalidOperationException($"Character {session.Character} has a body already or is not here.");
            }

            session.Body = body ?? throw new ArgumentNullException(nameof(body));

            // Spread out: not everybody at once after a restart.
            session.NextCheckpoint = _now + CheckpointSeconds * (0.5d + 0.5d * ((session.Character.GetHashCode() & 1023) / 1023d));
            var repairs = _world.Repair(session.Character);
            foreach (var repair in repairs)
            {
                if (!repair.Ok)
                {
                    Problem?.Invoke($"something in the stash of account {session.Account} could not be put right: {repair.Error}");
                }
            }

            return repairs;
        }

        public void KitGiven(CharacterSession session) => session.KitDue = false;

        /// <summary>
        /// It died: call it right after its items went to the body. <paramref name="itemsFell"/>: there were any.
        /// </summary>
        public void Died(CharacterSession session, bool itemsFell)
        {
            _link.Died(session.Character, itemsFell);
            session.KitDue = true;
            session.Place = null;
        }

        /// <summary>The player object goes: <paramref name="place"/> is where it stood, null when it was dead.</summary>
        public void BodyGone(CharacterSession session, CharacterPlace? place)
        {
            session.Body = null;
            session.Place = place;
        }

        /// <summary>Is a checkpoint of this one due? Says so once.</summary>
        public bool IsCheckpointDue(CharacterSession session)
        {
            if (_now < session.NextCheckpoint)
            {
                return false;
            }

            session.NextCheckpoint = _now + CheckpointSeconds;
            return true;
        }

        /// <summary>A checkpoint with the needs when the place has them (ADR 023 S8), else without: the API keeps its own.</summary>
        public void Checkpoint(CharacterSession session, in CharacterPlace place) =>
            _link.Checkpoint(session.Character, place.X, place.Y, place.Z, place.Yaw, place.HealthCentiHp, place.NeedsOrNull);

        // ------------------------------------------------------------------ the end

        /// <summary>
        /// Ends every session without client and body, the only place where one ends. Not while a ticket is being redeemed:
        /// the API may have said already that this very character is still here. Call it right before the link's Tick, so it
        /// gets its turn between two tickets.
        /// </summary>
        public void Tick(double now)
        {
            _now = now;
            if (_link.IsRedeeming)
            {
                return;
            }

            foreach (var session in _sessions.Values)
            {
                if (session.Client == null && session.Body == null)
                {
                    _ending.Add(session);
                }
            }

            foreach (var session in _ending)
            {
                if (session.IsLoaded)
                {
                    if (session.Place is { } place && !session.KitDue)
                    {
                        Checkpoint(session, place);
                    }

                    Unloading?.Invoke(session);
                    _world.UnloadCharacter(session.Character);
                }

                _link.Left(session.Character);
                _sessions.Remove(session.Character);
            }

            _ending.Clear();
        }
    }
}
