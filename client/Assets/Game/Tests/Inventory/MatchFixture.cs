using System;
using System.Collections.Generic;
using Game.Inventory.Match;
using Game.Net;
using Game.Net.Combat;
using Game.Weapons;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Game.Inventory.Tests
{
    internal struct ListWriter : IStateByteWriter
    {
        public List<byte> Bytes;
        public void WriteByte(byte value) => Bytes.Add(value);
    }

    internal struct ListReader : IStateByteReader
    {
        public byte[] Bytes;
        public int At;
        public int Remaining => Bytes.Length - At;
        public byte ReadByte() => Bytes[At++];
    }

    /// <summary>
    /// One player on both sides of a connection: the owner predicts its weapon step ahead, the server runs the same inputs
    /// later, and every message takes time. The same order as in FishNetPredictedMotor, without the library.
    /// </summary>
    internal sealed class TestPlayer : IInventoryPlayer, IInventoryLink
    {
        private readonly InventoryServer _server;
        private readonly List<(int At, Action Do)> _toOwner = new List<(int, Action)>();
        private readonly List<(int At, Action Do)> _toServer = new List<(int, Action)>();
        private readonly Dictionary<uint, (WeaponInput Input, WeaponState After)> _predicted =
            new Dictionary<uint, (WeaponInput, WeaponState)>();

        private readonly OwnerLoadoutHistory _history = new OwnerLoadoutHistory();
        private IPlayerItems _items;
        private WeaponState _state, _ownerState;
        private WeaponLoadout _loadout, _ownerLoadout;
        private uint _lastInput;
        private int _now;

        public TestPlayer(InventoryServer server, int clientId, int kitWeapon = -1)
        {
            _server = server;
            ClientId = clientId;
            Inventory.Link = this;
            Spawn(kitWeapon);
        }

        public readonly ClientInventory Inventory = new ClientInventory();

        /// <summary>One way, ticks.</summary>
        public int Delay = 2;

        /// <summary>Added to the tick the server announces a change for; negative = it comes too late.</summary>
        public int Margin = 4;

        /// <summary>The server's loadout changes never arrive (they always do in the game: the channel is reliable).</summary>
        public bool LosesChanges;

        /// <summary>The player has no tick to announce a change for (it has not started, or is gone).</summary>
        public bool NoChangeTick;

        public int ClientId { get; }
        public bool IsAlive { get; set; } = true;
        public int HealthCentiHp { get; set; } = 10000;
        public Vector3 Feet { get; set; }
        public Vector3 Eye => Feet + Vector3.up * 1.6f;
        public float Yaw { get; set; }
        public uint Carried { get; private set; }
        public ulong[] CarriedParts { get; private set; } = new ulong[4];
        public uint Worn { get; private set; } = WornItems.Unknown;
        public WeaponState State => _state;
        public WeaponLoadout Loadout => _loadout;
        public WeaponState OwnerState => _ownerState;
        public WeaponLoadout OwnerLoadout => _ownerLoadout;

        /// <summary>Reconciles in which the owner's weapon state was not the server's.</summary>
        public int Mismatches { get; private set; }

        /// <summary>Magazine and reserve messages that differed from what the owner predicted for their tick.</summary>
        public int AmmoCorrections { get; private set; }

        public int AmmoMessages { get; private set; }
        public int Reconciles { get; private set; }
        public int LateChanges { get; private set; }
        public int Changes { get; private set; }

        /// <summary>Of the late ones, those with other parts on a weapon (ADR 034).</summary>
        public int LateParts { get; private set; }

        /// <summary>Shots of the server's weapon step, over all lives.</summary>
        public int Shots { get; private set; }
        public long Bytes { get; private set; }

        /// <summary>Messages that told it what a body or crate holds.</summary>
        public int ContentsTold { get; private set; }

        /// <summary>The server's last answer by request id, also to what was sent past the client's own list.</summary>
        public readonly Dictionary<byte, InventoryReply> Heard = new Dictionary<byte, InventoryReply>();

        /// <summary>A new life; what is still under way for the old one is gone with its object.</summary>
        public void Spawn(int kitWeapon = -1)
        {
            IsAlive = true;
            _toOwner.Clear();
            _toServer.Clear();
            _items = _server.AddPlayer(this, kitWeapon, out var spawn);
            Assert.That(LoadoutChangeCodec.TryReadSpawn(spawn, TestMatch.Content, out _state, out _loadout));
            _ownerState = _state;
            _ownerLoadout = _loadout;
            _history.Reset(_loadout);
            _predicted.Clear();
            Inventory.Clear();
            _lastInput = 0;
        }

        /// <summary>One tick of the owner (a new input) and one of the server (the input that arrives now).</summary>
        public void Step(int now, WeaponInput input)
        {
            _now = now;
            Deliver(_toOwner);
            Predict((uint)now, input);
            var tick = (uint)now;
            _toServer.Add((now + Delay, () => Simulate(tick, input)));
            Deliver(_toServer);
        }

        public void Send(in InventoryRequest request)
        {
            var bytes = new List<byte>();
            var writer = new ListWriter { Bytes = bytes };
            InventoryCodec.WriteRequest(ref writer, request);
            _toServer.Add((_now + Delay, () =>
            {
                var reader = new ListReader { Bytes = bytes.ToArray() };
                Assert.That(InventoryCodec.ReadRequest(ref reader, out var read));
                _server.Receive(ClientId, read);
            }));
        }

        public void SendNews(InventoryMessage message)
        {
            if (!_server.Compose(ClientId, message))
            {
                return;
            }

            ContentsTold += message.Open.Count > 0 ? 1 : 0;
            foreach (var reply in message.Replies)
            {
                Heard[reply.Id] = reply.Result;
            }

            var bytes = new List<byte>();
            var writer = new ListWriter { Bytes = bytes };
            InventoryCodec.Write(ref writer, message);
            Bytes += bytes.Count;
            _toOwner.Add((_now + Delay, () =>
            {
                var reader = new ListReader { Bytes = bytes.ToArray() };
                var read = new InventoryMessage();
                Assert.That(InventoryCodec.Read(ref reader, read));
                Assert.That(reader.Remaining, Is.Zero);
                Inventory.Apply(read);
            }));
        }

        private void Deliver(List<(int At, Action Do)> messages)
        {
            for (var i = 0; i < messages.Count;)
            {
                if (messages[i].At > _now)
                {
                    i++;
                    continue;
                }

                var next = messages[i].Do;
                messages.RemoveAt(i);
                next();
            }
        }

        private void Predict(uint tick, WeaponInput input)
        {
            var before = _ownerState;
            var result = IsAlive ? WeaponSimulation.Step(ref _ownerState, input, _ownerLoadout, default) : default;
            _ownerLoadout.Apply(result, before);
            _history.AfterStep(tick, ref _ownerState, ref _ownerLoadout);
            _predicted[tick] = (input, _ownerState);
        }

        private void Simulate(uint tick, WeaponInput input)
        {
            _lastInput = tick;
            _items.BeforeStep(tick, ref _state, ref _loadout);
            var before = _state;
            var result = IsAlive ? WeaponSimulation.Step(ref _state, input, _loadout, default) : default;
            _loadout.Apply(result, before);
            Shots += result.Fired ? 1 : 0;
            if (result.RoundsLoaded > 0 || result.Holstered)
            {
                var slot = result.Holstered ? result.HolsteredSlot : before.Slot;
                var entry = _loadout.Get(slot);
                _toOwner.Add((_now + Delay, () => OnAmmo(tick, slot, entry.Magazine, entry.Reserve, result.Holstered, false)));
            }

            _items.AfterStep(tick, result, before, ref _state, ref _loadout);
            var state = _state;
            _toOwner.Add((_now + Delay, () => Reconcile(tick, state)));
        }

        private void Reconcile(uint tick, WeaponState state)
        {
            if (!_predicted.TryGetValue(tick, out var mine))
            {
                return;
            }

            Reconciles++;
            if (!mine.After.Equals(state))
            {
                Mismatches++;
            }

            _ownerState = state;
            _history.Restore(tick, ref _ownerLoadout);
            for (var replay = tick + 1; _predicted.TryGetValue(replay, out var next); replay++)
            {
                Predict(replay, next.Input);
            }
        }

        void IInventoryPlayer.ReadWeapons(out WeaponState weapon, out WeaponLoadout loadout)
        {
            weapon = _state;
            loadout = _loadout;
        }

        bool IInventoryPlayer.TryGetChangeTick(out uint tick)
        {
            tick = (uint)(_lastInput + 2 * Delay + Margin);
            return _lastInput != 0u && !NoChangeTick;
        }

        void IInventoryPlayer.SendLoadoutChange(byte[] bytes) => _toOwner.Add((_now + Delay, () =>
        {
            Assert.That(LoadoutChangeCodec.TryRead(bytes, TestMatch.Content, out var change));
            if (LosesChanges)
            {
                return;
            }

            Changes++;
            var late = _history.OnChange(change);
            LateChanges += late ? 1 : 0;
            LateParts += late && LoadoutChangeWatch.KindOf(change) == LoadoutChangeWatch.Kind.Parts ? 1 : 0;
        }));

        void IInventoryPlayer.SendMagazine(uint tick, int slot, in WeaponSlotLoadout entry)
        {
            var (magazine, reserve) = (entry.Magazine, entry.Reserve);
            _toOwner.Add((_now + Delay, () => OnAmmo(tick, slot, magazine, reserve, true, true)));
        }

        private void OnAmmo(uint tick, int slot, byte magazine, int reserve, bool holstered, bool afterChange)
        {
            AmmoMessages++;
            AmmoCorrections += _history.OnInventory(tick, slot, magazine, reserve, holstered, afterChange) ? 1 : 0;
        }

        void IInventoryPlayer.SetCarried(uint weapons) => Carried = weapons;

        void IInventoryPlayer.SetCarriedParts(ulong[] parts) => CarriedParts = (ulong[])parts.Clone();

        void IInventoryPlayer.SetWorn(uint worn) => Worn = worn;
    }

    /// <summary>A running match without a map: the floor is the player's own height wherever nothing is.</summary>
    internal sealed class TestMatch
    {
        /// <summary>The committed items and weapons.</summary>
        public static readonly ItemContent Content = new ItemContent(ItemCatalogDefinition.Load(),
            AssetDatabase.LoadAssetAtPath<WeaponCatalog>("Assets/Game/Content/Weapons/WeaponCatalog.asset"));

        public readonly InventoryServer Server = new InventoryServer();
        public readonly List<TestPlayer> Players = new List<TestPlayer>();
        private readonly InventoryMessage _message = new InventoryMessage();

        public TestMatch(Action<InventoryServer> before = null, SaveOptions saving = null)
        {
            before?.Invoke(Server);
            Server.Begin(Content, new InventoryLaunchOptions { NoLoot = true }, saving);
        }

        public int Now { get; private set; }

        private int _joined; // a client id is never used twice: somebody may have left

        public TestPlayer Join(Vector3 feet = default, int kitWeapon = -1)
        {
            var player = new TestPlayer(Server, ++_joined, kitWeapon) { Feet = feet };
            Players.Add(player);
            return player;
        }

        public void Run(int ticks, Func<TestPlayer, WeaponInput> input = null)
        {
            for (var i = 0; i < ticks; i++)
            {
                Now++;
                foreach (var player in Players)
                {
                    player.Step(Now, input != null ? input(player) : Hold(player));
                }

                Server.Tick((uint)Now);
                foreach (var player in Players)
                {
                    player.SendNews(_message);
                }

                Server.EndTick();
            }
        }

        public static WeaponInput Hold(TestPlayer player) => new WeaponInput
        {
            RequestedSlot = player.OwnerState.Slot, RequestedFireMode = player.OwnerState.Mode,
            TriggerSeq = player.OwnerState.SeenTriggerSeq, ReloadSeq = player.OwnerState.SeenReloadSeq,
        };

        public void AssertBooksBalance()
        {
            Assert.That(Server.Audit(), Is.Empty);
            Assert.That(Server.Mismatches, Is.Zero, "the weapon step and the items disagreed");
            Assert.That(Server.World.InternalErrors, Is.Zero);
        }
    }
}
