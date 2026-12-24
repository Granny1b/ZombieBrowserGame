using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Game.Inventory.Server;
using Game.Net;
using Game.Net.Combat;
using UnityEngine;

namespace Game.Inventory.Match
{
    /// <summary>
    /// The items of a running match (ADR 007 round 2): checks every request, runs it in the <see cref="InventoryWorld"/>,
    /// keeps the weapon steps in agreement with the items and tells each client what it may know. All changes go through
    /// <see cref="InventoryWorld"/>, and every commit comes past <see cref="OnCommitted"/>.
    /// </summary>
    public sealed partial class InventoryServer : IInventoryServer, IItemUses
    {
        // ADR 007 I6, I8, Q5.
        public const float BodySeconds = 10f * 60f;
        public const float DroppedSeconds = 10f * 60f;
        public const int MaxDropped = 1500;

        /// <summary>
        /// Of one character: a whole stash (200) and a full pack with what is worn (39), so an honest player loses nothing.
        /// When everybody reaches it, <see cref="MaxDropped"/> still leaves each of 24 players 62 things.
        /// </summary>
        public const int MaxDroppedEach = 240;

        public const int RequestsPerSecond = 10;
        public const int RequestBurst = 20;

        private const int MaxQueued = 16;
        private const int MaxRepliesPerTick = 32;
        private const int AuditSeconds = 5;
        private const string LogTag = "[Inventory]";

        private sealed class Character
        {
            public Guid Id;
            public IInventoryPlayer Player;
            public CharacterInventory Items;
            public CharacterWeapons Weapons;
            public bool Dead;

            /// <summary>Null when nothing is saved.</summary>
            public Game.Persistence.CharacterSession Session;

            public readonly Queue<InventoryRequest> Queue = new Queue<InventoryRequest>();
            public readonly HashSet<SlotAddress> Dirty = new HashSet<SlotAddress>();

            /// <summary>Its trade, questions and who it said no to (ADR 021).</summary>
            public readonly TradeState Trade = new TradeState();
        }

        private sealed class Client
        {
            public Character Character;
            public float Tokens = RequestBurst;
            public bool Reset;

            /// <summary>The body, crate or stash it has open, null = none.</summary>
            public Opening Open;

            public bool OpenChanged;
            public bool OpenReset;
            public readonly HashSet<int> OpenDirty = new HashSet<int>();
            public readonly List<InventoryMessage.Reply> Replies = new List<InventoryMessage.Reply>();
        }

        private readonly Dictionary<IInventoryPlayer, Character> _characters = new Dictionary<IInventoryPlayer, Character>();
        private readonly Dictionary<Guid, Character> _byId = new Dictionary<Guid, Character>();
        private readonly Dictionary<int, Client> _clients = new Dictionary<int, Client>();
        private readonly MatchJournal _journal = new MatchJournal();
        private readonly Dictionary<InventoryReply, int> _replies = new Dictionary<InventoryReply, int>();
        private readonly List<string> _problems = new List<string>();

        private ItemContent _content;
        private InventoryWorld _world;
        private LootSpots _spots;
        private InventoryLaunchOptions _options;
        private uint _tick;
        private bool _inTick;
        private int _audits;
        private int _problemCount;
        private int _mismatches;
        private int _announcements;
        private long _roundsFired; // taken from the weapon items; equals the shots of the weapon step when every player has left
        private int _deaths;

        internal InventoryWorld World => _world;
        internal MatchJournal Journal => _journal;
        internal Guid CharacterIdOf(IInventoryPlayer player) => _characters[player].Id;
        internal IReadOnlyDictionary<InventoryReply, int> Replies => _replies;

        private static uint TickRate => NetworkTimings.ServerTickRate;

        /// <summary>
        /// Who starts a use of an item with a use time (ADR 023 S4). Null = <see cref="ItemUses.Handler"/>; both null = such
        /// items are used up at once, as before.
        /// </summary>
        public IItemUseHandler UseHandler { get; set; }

        public void Begin(ItemContent content, InventoryLaunchOptions options, SaveOptions saving = null)
        {
            _content = content;
            _options = options;
            PrepareSaving(saving);
            _world = new InventoryWorld(content.Catalog, content.Carry, _journal);
            BeginSaving(saving);
            _spots = new LootSpots(_world, content);
            var secret = new byte[8];
            using (var random = RandomNumberGenerator.Create())
            {
                random.GetBytes(secret);
            }

            _spots.Begin(options, BitConverter.ToUInt64(secret, 0), TickRate,
                (container, position) => AddContainer(GroundKind.Crate, container, position));
            AddChests();
            Debug.Log($"{LogTag} server: {content.Describe()}, {_spots.Count} loot spots, {_chests} stash chests" +
                      (options.TestRefillS > 0f ? $", TEST refill after {options.TestRefillS} s" : string.Empty) +
                      (options.Audit ? ", item audit on" : string.Empty));
        }

        // ------------------------------------------------------------------ players

        public IPlayerItems AddPlayer(IInventoryPlayer player, int kitWeapon, out byte[] spawn)
        {
            var session = _link != null ? SessionOf(player.ClientId) : null;
            if (_link != null && session == null)
            {
                throw new InvalidOperationException($"Client {player.ClientId} has no character. Ask {nameof(MaySpawn)} first.");
            }

            var id = session?.Character ?? Guid.NewGuid();
            var items = session != null ? _world.FindCharacter(id) : _world.AddCharacter(id);
            if (session == null)
            {
                _world.LoadStash(id, id, UnsavedStashSlots, Array.Empty<StoredItem>(), new List<HeldBackItem>());
            }

            var character = new Character { Id = id, Player = player, Items = items, Session = session };
            character.Weapons = new CharacterWeapons(_world, _content, player, items) { Committed = OnCommitted };
            _characters.Add(player, character);
            _byId.Add(id, character);
            var client = ClientOf(player.ClientId);
            client.Character = character;
            client.Reset = true;
            CloseOpen(client);

            var startItem = -1;
            if (session != null)
            {
                Enter(character);
            }

            if (session == null || session.KitDue)
            {
                var specs = KitItems.Of(_content, kitWeapon, out startItem);
                AddTestSurvivalKit(specs);
                AddTestParts(specs);
                var kit = _world.GiveKit(id, specs);
                if (!kit.Ok)
                {
                    Debug.LogError($"{LogTag} the starter kit was refused: {kit.Error}");
                }

                OnCommitted(kit);
                if (session != null && kit.Changes.Count > 0)
                {
                    _sessions.KitGiven(session);
                }
            }

            var start = 0;
            for (var slot = 0; slot < 4; slot++)
            {
                if (!items.Equipment[slot].IsEmpty && items.Equipment[slot].Item == startItem)
                {
                    start = slot;
                }
            }

            spawn = character.Weapons.Spawn(start);
            return character.Weapons;
        }

        /// <summary>TEST ONLY (<c>-partsKit</c>): the parts most guns take, so bots have something to fit.</summary>
        private void AddTestParts(List<ItemSpec> specs)
        {
            if (!_options.PartsKit)
            {
                return;
            }

            foreach (var id in new[] { "attachment.silencer", "attachment.sight_red_dot", "attachment.magazine_large" })
            {
                KitItems.Add(_content, specs, id, 1);
            }
        }

        /// <summary>
        /// TEST ONLY (<c>-survivalKit N</c>, <see cref="SurvivalHooks.TestKitEach"/>): N of each item that heals, stops
        /// bleeding, feeds or quenches thirst go into the new life's kit, after its weapons: the same one commit, journaled
        /// as the starter kit. By the items' effects, never by their ids.
        /// </summary>
        private void AddTestSurvivalKit(List<ItemSpec> specs)
        {
            var each = SurvivalHooks.TestKitEach;
            if (each <= 0)
            {
                return;
            }

            var catalog = _content.Catalog;
            for (var item = 0; item < catalog.Count; item++)
            {
                var settings = catalog[item];
                if (settings != null && settings.Usable && settings.UseTicks > 0 &&
                    (settings.HealCentiHp > 0 || settings.StopsBleeding || settings.FoodPermille > 0 || settings.WaterPermille > 0))
                {
                    KitItems.Add(_content, specs, settings.Id, each);
                }
            }
        }

        public void OnDied(IInventoryPlayer player)
        {
            if (!_characters.TryGetValue(player, out var character) || character.Dead)
            {
                return;
            }

            _deaths++;
            Finish(character);
            var result = _world.MoveToBody(character.Id, out var body);
            if (character.Session != null)
            {
                if (result.Ok)
                {
                    _sessions.Died(character.Session, result.Changes.Count > 0); // before any other operation
                }
                else
                {
                    _link.Fail($"a dead player's items could not be moved to a body: {result.Error}");
                }
            }

            if (body == null)
            {
                Debug.LogError($"{LogTag} no body for a dead player: {result.Error}");
            }
            else if (body.IsEmpty)
            {
                _world.RemoveContainer(body.Id);
            }
            else
            {
                var thing = AddContainer(GroundKind.Body, body.Id, OnFloor(player.Feet));
                thing.Expires = _tick + (uint)(BodySeconds * TickRate);
                _bodies.Enqueue(thing);
            }

            OnCommitted(result);
        }

        public int ArmorPermille(IInventoryPlayer player, HitboxRegion region) =>
            TryGetArmor(player, region, out var worn) ? _content.Catalog[worn.Item].ArmorPermille : 0;

        public void WearArmor(IInventoryPlayer player, HitboxRegion region, int centiHp)
        {
            if (centiHp > 0 && TryGetArmor(player, region, out var worn))
            {
                OnCommitted(_world.Wear(worn.Id, (centiHp + 99) / 100));
            }
        }

        /// <summary>The vest protects the body, the helmet the head. Worn out it stops nothing.</summary>
        private bool TryGetArmor(IInventoryPlayer player, HitboxRegion region, out ItemInstance worn)
        {
            worn = default;
            if (region != HitboxRegion.Torso && region != HitboxRegion.Head ||
                !_characters.TryGetValue(player, out var character) || character.Dead)
            {
                return false;
            }

            worn = character.Items.Equipment[(int)(region == HitboxRegion.Torso ? EquipSlot.Armor : EquipSlot.Helmet)];
            return !worn.IsEmpty && worn.Durability > 0;
        }

        public void RemovePlayer(IInventoryPlayer player)
        {
            if (!_characters.TryGetValue(player, out var character))
            {
                return;
            }

            var isAlive = !character.Dead;
            if (isAlive)
            {
                Finish(character);
            }

            if (character.Session != null)
            {
                _sessions.BodyGone(character.Session, isAlive ? PlaceOf(player) : default(Game.Persistence.CharacterPlace?));
            }
            else if (isAlive)
            {
                // Left the match. Nothing is saved, so what it carries goes with it, on record (ADR 007 Q7).
                OnCommitted(_world.MoveToBody(character.Id, out var body));
                if (body != null)
                {
                    OnCommitted(_world.RemoveContainer(body.Id));
                }
            }

            if (character.Session == null)
            {
                RemoveUnsaved(character);
            }

            _mismatches += character.Weapons.Mismatches;
            _announcements += character.Weapons.Announcements;
            _characters.Remove(player);
            _byId.Remove(character.Id);
            ForgetTrader(character);
            foreach (var client in _clients.Values)
            {
                if (client.Character == character)
                {
                    client.Character = null;
                }
            }
        }

        public bool TryLook(IInventoryPlayer player, List<CarriedItem> into)
        {
            into.Clear();
            if (!_characters.TryGetValue(player, out var character))
            {
                return false;
            }

            if (!character.Dead)
            {
                SyncRounds(character); // as before every save: also what was fired since the last reload
            }

            Look(InventoryPlace.Equipment, character.Items.Equipment, into);
            Look(InventoryPlace.Backpack, character.Items.Backpack, into);
            return true;
        }

        private static void Look(InventoryPlace place, ItemContainer container, List<CarriedItem> into)
        {
            for (var slot = 0; slot < container.SlotCount; slot++)
            {
                if (!container[slot].IsEmpty)
                {
                    into.Add(new CarriedItem(place, slot, container[slot]));
                }
            }
        }

        /// <summary>Nothing under way happens any more, and every fired round is on record.</summary>
        private void Finish(Character character)
        {
            EndTrading(character, TradeEnd.Gone); // before anything else happens to its items
            character.Dead = true;
            SyncRounds(character);
            character.Weapons.Close();
            foreach (var request in character.Queue)
            {
                Answer(character, request.Id, InventoryReply.Dead, 0);
            }

            character.Queue.Clear();
            if (_clients.TryGetValue(character.Player.ClientId, out var client) && client.Character == character)
            {
                CloseOpen(client);
            }
        }

        private static void SyncRounds(Character character)
        {
            character.Player.ReadWeapons(out var weapon, out var loadout);
            character.Weapons.SyncRounds(weapon, loadout);
        }

        public void ForgetClient(int clientId)
        {
            if (_joins.TryGetValue(clientId, out var join))
            {
                _sessions.ClientGone(join);
                _joins.Remove(clientId);
            }

            if (_clients.TryGetValue(clientId, out var leaving) && leaving.Character != null)
            {
                EndTrading(leaving.Character, TradeEnd.Gone); // the body stays, but nobody plays it
            }

            if (_clients.Remove(clientId, out var client))
            {
                CloseOpen(client); // a deposit that still waits asks whether it is open
            }

            _ground.Forget(clientId);
        }

        private Client ClientOf(int clientId)
        {
            if (!_clients.TryGetValue(clientId, out var client))
            {
                _clients.Add(clientId, client = new Client());
            }

            return client;
        }

        // ------------------------------------------------------------------ requests

        public void Receive(int clientId, in InventoryRequest request)
        {
            var client = ClientOf(clientId);
            var character = client.Character;
            if (client.Tokens < 1f)
            {
                Answer(client, request.Id, InventoryReply.TooFast, 0);
                return;
            }

            client.Tokens -= 1f;
            if (character == null || character.Dead || !character.Player.IsAlive)
            {
                Answer(client, request.Id, InventoryReply.Dead, 0);
            }
            else if (request.Kind.IsTrade())
            {
                ReceiveTrade(client, character, request);
            }
            else if (character.Queue.Count >= MaxQueued)
            {
                Answer(client, request.Id, InventoryReply.TooFast, 0);
            }
            else
            {
                character.Queue.Enqueue(request);
                Pump(client, character);
            }
        }

        // One after the other: a request that waits for its weapon change holds the next ones.
        private void Pump(Client client, Character character)
        {
            while (character.Queue.Count > 0 && !character.Dead && !character.Weapons.HasDeferred && !character.Weapons.IsHeld &&
                   character.Player.TryGetChangeTick(out _))
            {
                var request = character.Queue.Dequeue();
                var answer = Prepare(client, character, request, out var operation);
                if (operation == null)
                {
                    Answer(client, request.Id, answer, 0);
                    continue;
                }

                // Rounds fired so far: the weight and a dropped weapon must be right.
                SyncRounds(character);
                character.Weapons.Request(operation, result =>
                {
                    if (request.Kind == InventoryRequestKind.Drop)
                    {
                        var thrown = result.Changes.Count > 0 && _content.WeaponOf(result.Changes[0].After.Item) >= 0;
                        _dropAt = InFrontOf(character.Player, thrown ? ThrowDistance : 0.6f);
                    }

                    _dropBy = character.Id;
                    OnCommitted(result);
                    Answer(character, request.Id, (InventoryReply)result.Error, result.Amount);
                });
            }
        }

        /// <summary>
        /// Everything <see cref="InventoryWorld"/> cannot know: that the thing is close enough, or in the open container.
        /// No operation = it ends here with the returned answer.
        /// </summary>
        private InventoryReply Prepare(Client client, Character character, InventoryRequest request,
            out Func<InventoryWorld, InventoryResult> operation)
        {
            operation = null;
            if (request.Kind == InventoryRequestKind.Open)
            {
                return Open(client, character, request.Handle);
            }

            if (request.Kind == InventoryRequestKind.Close)
            {
                CloseOpen(client);
                return InventoryReply.Done;
            }

            if (!_items.TryGetValue(request.Handle, out var item) || !_world.TryFind(item, out var at, out var found))
            {
                return (InventoryReply)InventoryError.ItemGone;
            }

            var container = _world.FindContainer(at.Container);
            if (container == _world.Ground)
            {
                if (!InReach(character.Player, _onGround[item].Position))
                {
                    return InventoryReply.TooFar;
                }
            }
            else if (!container.Owner.IsCharacter(character.Id))
            {
                // Another player's, or in a body or crate that is not open: the answer tells nothing about either.
                if (client.Open == null || client.Open.Container != at.Container)
                {
                    return (InventoryReply)InventoryError.ItemGone;
                }

                var mayUse = MayUse(character, client.Open);
                if (mayUse != InventoryReply.Done)
                {
                    return mayUse;
                }
            }

            var id = character.Id;
            var amount = request.Amount == 0 ? InventoryWorld.All : request.Amount;
            switch (request.Kind)
            {
                case InventoryRequestKind.Pickup:
                    if (!IsOpenStash(client, at.Container))
                    {
                        operation = w => w.Pickup(id, item, amount);
                        break;
                    }

                    var opened = client.Open;
                    operation = w => StillOpen(client, character, opened) is var mayTake && mayTake != InventoryReply.Done
                        ? InventoryResult.Refused((InventoryError)mayTake)
                        : w.Take(id, item, amount);
                    break;
                case InventoryRequestKind.Drop:
                    operation = w => w.Drop(id, item, amount);
                    break;
                case InventoryRequestKind.Split:
                    operation = w => w.Split(id, item, amount);
                    break;
                case InventoryRequestKind.Use:
                    var uses = UseHandler ?? ItemUses.Handler;
                    if (uses != null && _content.Catalog[found.Item].UseTicks > 0)
                    {
                        return BeginUse(uses, character, request.Handle, item, at, found);
                    }

                    var units = Math.Max(1, request.Amount);
                    operation = w => w.Use(id, item, units);
                    break;
                case InventoryRequestKind.Move:
                    if (request.Place == InventoryPlace.Open && client.Open == null)
                    {
                        return InventoryReply.NotOpen;
                    }

                    var mayPut = request.Place == InventoryPlace.Open ? MayUse(character, client.Open) : InventoryReply.Done;
                    if (mayPut != InventoryReply.Done)
                    {
                        return mayPut;
                    }

                    var target = request.Place switch
                    {
                        InventoryPlace.Equipment => character.Items.Equipment.Id,
                        InventoryPlace.Backpack => character.Items.Backpack.Id,
                        _ => client.Open.Container,
                    };
                    var to = new SlotAddress(target, request.Slot);

                    // A move that takes a weapon from the weapon step runs a moment later: what was checked here must still
                    // be so then. Tick closes a body or crate that is out of reach.
                    var open = request.Place == InventoryPlace.Open ||
                               container != _world.Ground && !container.Owner.IsCharacter(id)
                        ? client.Open
                        : null;
                    var any = request.Slot == InventoryRequest.AnySlot;
                    var wear = request.Place == InventoryPlace.Equipment;
                    operation = w =>
                    {
                        var still = open != null ? StillOpen(client, character, open) : InventoryReply.Done;
                        return still != InventoryReply.Done ? InventoryResult.Refused((InventoryError)still)
                            : !w.TryFind(item, out var now, out _) || now.Container != at.Container
                                ? InventoryResult.Refused(InventoryError.ItemGone)
                                : !any ? w.Move(id, item, to, amount) : wear ? w.Equip(id, item) : w.Put(id, item, target, amount);
                    };
                    break;
                case InventoryRequestKind.Fit:
                case InventoryRequestKind.Unfit:
                    return PreparePart(character, request, item, out operation);
                default:
                    return InventoryReply.BadRequest;
            }

            return InventoryReply.Done;
        }

        // ------------------------------------------------------------------ timed use (ADR 023 S4)

        /// <summary>
        /// The survival feature starts the use; nothing is used up now. Only what the character carries: what it would use up
        /// at once (<see cref="InventoryWorld.Use"/>) is refused the same way here.
        /// </summary>
        private InventoryReply BeginUse(IItemUseHandler uses, Character character, uint handle, Guid item, SlotAddress at,
            in ItemInstance found)
        {
            if (!IsCarried(character, at.Container))
            {
                return (InventoryReply)InventoryError.NotYours;
            }

            var settings = _content.Catalog[found.Item];
            if (!settings.Usable)
            {
                return (InventoryReply)InventoryError.NotUsable;
            }

            return uses.Begin(new ItemUseStart(character.Player.ClientId, character.Player, character.Id, item, handle, found.Item,
                settings, HandledTick, this));
        }

        /// <summary>
        /// The server tick a request is handled for. One that arrives is handled at once, before the next tick runs (the
        /// survival feature runs after this server in it); one that waited is handled in <see cref="Tick"/>, in its tick.
        /// </summary>
        private uint HandledTick => _inTick ? _tick : _tick + 1u;

        /// <summary>
        /// The end of a timed use: the same <see cref="InventoryWorld.Use"/> as an instant one, journaled <c>used</c>. Runs at
        /// once (a usable item with a use time is never a weapon or ammo, <see cref="ItemCatalog"/>), so everything is checked
        /// here, now, and not when the use started.
        /// </summary>
        public bool ConsumeForUse(int clientId, Guid item, int catalogIndex)
        {
            if (!_clients.TryGetValue(clientId, out var client) || client.Character == null)
            {
                return false;
            }

            // A trade's hand-over holds the items until the other side's tick: wait for nothing, the use just fails.
            var character = client.Character;
            if (character.Dead || !character.Player.IsAlive || character.Weapons.IsHeld ||
                !_world.TryFind(item, out var at, out var value) || value.Item != catalogIndex || !IsCarried(character, at.Container))
            {
                return false;
            }

            var settings = _content.Catalog[value.Item];
            if (settings.UseTicks <= 0 || settings.Category == ItemCategory.Weapon || settings.Category == ItemCategory.Ammo)
            {
                return false;
            }

            var result = _world.Use(character.Id, item, 1);
            OnCommitted(result);
            return result.Ok;
        }

        /// <summary>In its own backpack or worn: not the stash, an open crate or the ground.</summary>
        private static bool IsCarried(Character character, int container) =>
            container == character.Items.Backpack.Id || container == character.Items.Equipment.Id;

        private InventoryReply Open(Client client, Character character, uint handle)
        {
            if (!_ground.TryGet(handle, out var thing) || thing.Kind == GroundKind.Item)
            {
                return (InventoryReply)InventoryError.UnknownContainer;
            }

            if (!InReach(character.Player, thing.Position))
            {
                return InventoryReply.TooFar;
            }

            if (thing.Kind == GroundKind.Stash)
            {
                return OpenStash(client, character, thing);
            }

            ShowOpening(client, new Opening(thing, thing.Container));
            var container = _world.FindContainer(thing.Container);
            for (var slot = 0; slot < container.SlotCount; slot++)
            {
                if (!container[slot].IsEmpty)
                {
                    client.OpenDirty.Add(slot);
                }
            }

            return InventoryReply.Done;
        }

        private static void CloseOpen(Client client)
        {
            if (client.Open != null)
            {
                client.Open = null;
                client.OpenChanged = client.OpenReset = true;
                client.OpenDirty.Clear();
            }
        }

        private static bool InReach(IInventoryPlayer player, Vector3 position) =>
            InventoryReach.InReach(player.Feet, player.Eye, position, InventoryReach.Metres);

        private void Answer(Character character, byte request, InventoryReply reply, int amount)
        {
            if (_clients.TryGetValue(character.Player.ClientId, out var client) && client.Character == character)
            {
                Answer(client, request, reply, amount);
            }
        }

        private void Answer(Client client, byte request, InventoryReply reply, int amount)
        {
            _replies.TryGetValue(reply, out var count);
            _replies[reply] = count + 1;
            if (client.Replies.Count < MaxRepliesPerTick)
            {
                client.Replies.Add(new InventoryMessage.Reply { Id = request, Result = reply, Amount = amount });
            }
        }

        // ------------------------------------------------------------------ every tick

        public void Tick(uint tick)
        {
            _tick = tick;
            _inTick = true;
            try
            {
                RunTick(tick);
            }
            finally
            {
                _inTick = false;
            }
        }

        private void RunTick(uint tick)
        {
            TickSaving();
            foreach (var client in _clients.Values)
            {
                client.Tokens = Mathf.Min(RequestBurst, client.Tokens + (float)RequestsPerSecond / TickRate);
                if (client.Character == null)
                {
                    continue;
                }

                if (client.Open != null && MustClose(client.Character, client.Open))
                {
                    CloseOpen(client);
                }

                Pump(client, client.Character);
            }

            TickTrades();

            _spots.Tick(tick, TickRate, IsPlayerNear, PlaceLoot);
            ExpireGround();
            if (_options.Audit && tick % (AuditSeconds * TickRate) == 0u)
            {
                Audit();
            }
        }

        private bool IsPlayerNear(Vector3 position, float metres)
        {
            foreach (var character in _characters.Values)
            {
                if (!character.Dead && (character.Player.Feet - position).sqrMagnitude < metres * metres)
                {
                    return true;
                }
            }

            return false;
        }

        public bool Compose(int clientId, InventoryMessage m)
        {
            m.Clear();
            if (!_clients.TryGetValue(clientId, out var client))
            {
                return false;
            }

            m.Replies.AddRange(client.Replies);
            client.Replies.Clear();
            var character = client.Character;
            if (character != null)
            {
                m.Reset = client.Reset;
                client.Reset = false;
                foreach (var at in character.Dirty)
                {
                    var equipment = at.Container == character.Items.Equipment.Id;
                    var item = (equipment ? character.Items.Equipment : character.Items.Backpack)[at.Slot];
                    m.Own.Add(SlotOf(equipment ? InventoryPlace.Equipment : InventoryPlace.Backpack, at.Slot, item));
                }

                character.Dirty.Clear();
                _ground.Compose(clientId, character.Player.Feet, m);
                ComposeTrade(character, m);
            }

            if (client.OpenChanged)
            {
                m.HasOpen = true;
                m.OpenReset = client.OpenReset;
                if (client.Open != null)
                {
                    var container = _world.FindContainer(client.Open.Container);
                    m.OpenHandle = client.Open.Handle;
                    m.OpenSlots = (byte)container.SlotCount;
                    m.OpenIsStash = client.Open.IsStash;
                    m.OpenUsable = (byte)(client.Open.IsStash ? character.Items.Stash.UsableSlots : 0);
                    foreach (var slot in client.OpenDirty)
                    {
                        var view = SlotOf(InventoryPlace.Open, slot, container[slot]);
                        view.Lock = client.Open.LockOf(slot);
                        m.Open.Add(view);
                    }
                }

                client.OpenChanged = client.OpenReset = false;
                client.OpenDirty.Clear();
            }

            return !m.IsEmpty;
        }

        public void EndTick() => _ground.EndTick();

        private InventoryMessage.OwnSlot SlotOf(InventoryPlace place, int slot, in ItemInstance item)
        {
            var view = new InventoryMessage.OwnSlot { Place = place, Slot = (byte)slot };
            if (!item.IsEmpty)
            {
                view.Item = new ItemView
                {
                    Handle = HandleOf(item.Id), Item = item.Item, Quantity = item.Quantity, Durability = item.Durability,
                    LoadedRounds = item.LoadedRounds, Parts = item.Parts,
                };
            }

            return view;
        }

        // ------------------------------------------------------------------ audit and stats

        /// <summary>Counts every item of the match and compares it with the weapon steps. Returns this round's problems.</summary>
        internal IReadOnlyList<string> Audit()
        {
            _audits++;
            _problems.Clear();
            _problems.AddRange(_world.FindProblems());
            foreach (var character in _characters.Values)
            {
                if (!character.Dead)
                {
                    character.Player.ReadWeapons(out var weapon, out var loadout);
                    character.Weapons.FindProblems(weapon, loadout, _problems);
                }
            }

            var lying = 0;
            for (var slot = 0; slot < _world.Ground.SlotCount; slot++)
            {
                lying += _world.Ground[slot].IsEmpty ? 0 : 1;
            }

            if (_onGround.Count != lying)
            {
                _problems.Add($"{_onGround.Count} things are shown on the ground, {lying} items lie there.");
            }

            _problemCount += _problems.Count;
            foreach (var problem in _problems)
            {
                Debug.LogError($"{LogTag} {problem}");
            }

            return _problems;
        }

        internal int Mismatches
        {
            get
            {
                var mismatches = _mismatches;
                foreach (var character in _characters.Values)
                {
                    mismatches += character.Weapons.Mismatches;
                }

                return mismatches;
            }
        }

        public void AppendJson(StringBuilder json)
        {
            var announcements = _announcements;
            foreach (var character in _characters.Values)
            {
                announcements += character.Weapons.Announcements;
            }

            json.AppendFormat(CultureInfo.InvariantCulture,
                "\"audits\":{0},\"problems\":{1},\"internalErrors\":{2},\"mismatches\":{3},\"loadoutChanges\":{4},\"onGround\":{5}," +
                "\"containers\":{6},\"deaths\":{7},\"refills\":{8},\"journal\":{9},\"roundsFired\":{10},\"replies\":{{",
                _audits, _problemCount, _world.InternalErrors, Mismatches, announcements, _onGround.Count, _containers.Count, _deaths,
                _spots.Refills, _journal.Total, _roundsFired);
            var first = true;
            foreach (var pair in _replies)
            {
                // FirstMatchReply and TooFar are the same number.
                var name = pair.Key == InventoryReply.TooFar ? "TooFar"
                    : pair.Key == InventoryReply.Done || pair.Key > InventoryReply.TooFar ? pair.Key.ToString()
                    : ((InventoryError)pair.Key).ToString();
                json.Append(first ? "\"" : ",\"").Append(name).Append("\":").Append(pair.Value);
                first = false;
            }

            json.Append('}');
            AppendTradeJson(json);
            AppendSaves(json);
        }
    }
}
