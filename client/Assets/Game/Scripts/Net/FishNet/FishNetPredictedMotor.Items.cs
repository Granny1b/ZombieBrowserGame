using System;
using System.Collections.Generic;
using FishNet.Connection;
using FishNet.Object;
using FishNet.Object.Synchronizing;
using Game.Inventory;
using Game.Net.Combat;
using Game.Player;
using UnityEngine;

namespace Game.Net.FishNet
{
    /// <summary>
    /// The player's weapons come from its items (ADR 007 I5). The server's inventory (<see cref="FishNetInventory.Server"/>)
    /// sees the player through <see cref="IInventoryPlayer"/>, is called around every weapon step, and its changes reach the
    /// owner as <see cref="LoadoutChange"/> messages for an input tick that the owner has not predicted yet.
    /// </summary>
    public sealed partial class FishNetPredictedMotor : IInventoryPlayer
    {
        /// <summary>
        /// Ticks on top of the round trip and the waiting inputs before a loadout change applies: jitter, and the tick in
        /// which the message is read.
        /// </summary>
        private const int ChangeMarginTicks = 4;

        /// <summary>Before the round trip is measured: that of a slow client.</summary>
        private const int UnmeasuredRoundTripTicks = 14;

        /// <summary>
        /// The longest round trip a change waits for. A client can make its measured one as long as it likes by answering pings
        /// late, and everything it asked for would wait that long; one that is really slower is corrected instead.
        /// </summary>
        private const int MaxRoundTripTicks = 30;

        private const uint NothingCarried = uint.MaxValue;

        // Server -> owner, with the spawn message: the first loadout (LoadoutChangeCodec.TryReadSpawn). Null = no items in
        // this build, then both sides build the starter kit themselves.
        private readonly SyncVar<byte[]> _spawnLoadout =
            new SyncVar<byte[]>(null, new SyncTypeSettings(WritePermission.ServerOnly, ReadPermission.OwnerOnly));

        // Server -> everyone: the weapons that hang on the body (IInventoryPlayer.SetCarried). 4 B, only on a change.
        private readonly SyncVar<uint> _carried =
            new SyncVar<uint>(NothingCarried, new SyncTypeSettings(WritePermission.ServerOnly, ReadPermission.Observers));

        // Server -> everyone: the parts on them (ADR 034), only while there are any, with the slot in the hands in front: two
        // equal guns may have different parts. At most 25 B, on a change or a switch. Null = none.
        private readonly SyncVar<byte[]> _carriedParts =
            new SyncVar<byte[]>(null, new SyncTypeSettings(WritePermission.ServerOnly, ReadPermission.Observers));

        private readonly ulong[] _serverParts = new ulong[4];
        private readonly List<byte> _partsBytes = new List<byte>(25);
        private readonly ulong[] _shownParts = new ulong[4]; // a remote player's, read from _readParts
        private byte[] _readParts;
        private int _shownSlot = -1;

        // Server -> everyone, the owner too: helmet, vest and backpack (WornItems). 4 B, only on a change.
        private readonly SyncVar<uint> _worn =
            new SyncVar<uint>(WornItems.Unknown, new SyncTypeSettings(WritePermission.ServerOnly, ReadPermission.Observers));

        private uint _shownWorn = WornItems.Unknown;
        private IInventoryServer _inventory; // server: the one this player was added to
        private IPlayerItems _items;
        private int _clientId = -1;
        private uint _lastInputTick; // server: the newest input tick it simulated
        private NetRoundTrip _netRoundTrip;
        private LoadoutChangeWatch _changeWatch; // null = not a bot

        // Owner: the state and weapons right after the step that fired, before a loadout change of the same tick.
        private MotorState _firedState;
        private WeaponLoadout _firedLoadout;

        /// <summary>Server: loadout changes sent to owners since start (server stats).</summary>
        public static long ServerLoadoutChanges { get; private set; }

        /// <summary>Server: the client this player belongs to, also after it left (ADR 007 Q7).</summary>
        public int ClientId => _clientId;

        // ------------------------------------------------------------------ IInventoryPlayer

        bool IInventoryPlayer.IsAlive => !IsDeadView;
        Vector3 IInventoryPlayer.Feet => _state.Position;
        Vector3 IInventoryPlayer.Eye => HitboxLayout.Eye(_state.Position, _state.Posture);
        float IInventoryPlayer.Yaw => _state.Yaw;
        int IInventoryPlayer.HealthCentiHp => _combat != null ? _combat.HealthCentiHp : 0;

        void IInventoryPlayer.ReadWeapons(out WeaponState weapon, out WeaponLoadout loadout)
        {
            weapon = _state.Weapon;
            loadout = _loadout;
        }

        bool IInventoryPlayer.TryGetChangeTick(out uint tick)
        {
            tick = _lastInputTick + 1u;
            if (_lastInputTick == 0u || !Owner.IsValid)
            {
                return false;
            }

            if (!Owner.IsLocalClient) // a host's own player is the server's
            {
                _netRoundTrip = _netRoundTrip != null ? _netRoundTrip : GetComponent<NetRoundTrip>();
                var roundTrip = _netRoundTrip != null ? _netRoundTrip.RoundTripTicks : RoundTripEstimate.NotMeasured;
                var waiting = _replicateQueue != null ? _replicateQueueCount(_replicateQueue) : 0;
                tick = _lastInputTick + (uint)(waiting + ChangeMarginTicks +
                                               (double.IsNaN(roundTrip) ? UnmeasuredRoundTripTicks
                                                   : Mathf.Min(MaxRoundTripTicks, Mathf.CeilToInt((float)roundTrip))));
            }

            return true;
        }

        void IInventoryPlayer.SendLoadoutChange(byte[] change)
        {
            if (Owner.IsValid && !Owner.IsLocalClient)
            {
                ServerLoadoutChanges++;
                LoadoutChangeTargetRpc(Owner, change);
            }
        }

        void IInventoryPlayer.SendMagazine(uint tick, int slot, in WeaponSlotLoadout entry)
        {
            if (Owner.IsValid && !Owner.IsLocalClient)
            {
                ServerInventoryMessages++;
                WeaponInventoryTargetRpc(Owner, tick, (byte)slot, entry.Magazine,
                    (ushort)Mathf.Clamp(entry.Reserve, 0, ushort.MaxValue), true, true);
            }
        }

        void IInventoryPlayer.SetCarried(uint weapons)
        {
            if (_carried.Value != weapons)
            {
                _carried.Value = weapons;
            }
        }

        void IInventoryPlayer.SetCarriedParts(ulong[] parts)
        {
            Array.Copy(parts, _serverParts, _serverParts.Length);
            SendCarriedParts();
        }

        /// <summary>Server: after the parts changed, or the weapon in the hands.</summary>
        private void SendCarriedParts()
        {
            var bytes = WeaponsParts.Write(_state.Weapon.Slot, _serverParts, _partsBytes);
            if (!WeaponsParts.Same(bytes, _carriedParts.Value))
            {
                _carriedParts.Value = bytes?.ToArray();
            }
        }

        /// <summary>
        /// The parts on the weapon in a slot, for the picture: a remote player's from the server, else from the loadout. Slot
        /// -1 = the weapon in the hands.
        /// </summary>
        private ulong PartsAt(int slot)
        {
            if (!_isRemoteView)
            {
                return _loadout.Get(slot < 0 ? _state.Weapon.Slot : slot).Parts;
            }

            if (!IsDeadView && !ReferenceEquals(_readParts, _carriedParts.Value)) // a dead player's weapon keeps its parts
            {
                _readParts = _carriedParts.Value;
                _shownSlot = WeaponsParts.TryRead(_readParts, _shownParts);
            }

            slot = slot < 0 ? _shownSlot : slot;
            return slot >= 0 ? _shownParts[slot] : 0UL;
        }

        public void SetWorn(uint worn)
        {
            if (_worn.Value != worn)
            {
                _worn.Value = worn;
            }
        }

        /// <summary>
        /// Client visuals only (ADR 028): what the server says this player wears. A body on the ground keeps what it wore when it
        /// died, although its items lie in the bag beside it by then.
        /// </summary>
        private void ShowWorn()
        {
            var worn = _worn.Value;
            if (worn == _shownWorn || IsDeadView || !IsClientStarted || _visual == null || _visual.Gear == null)
            {
                return;
            }

            if (WornItems.TryUnpack(worn, ItemContent.Active?.Catalog, out var look))
            {
                _shownWorn = worn;
                _visual.Gear.Wear(look);
            }
        }

        [TargetRpc]
        private void LoadoutChangeTargetRpc(NetworkConnection target, byte[] bytes)
        {
            if (IsServerStarted)
            {
                return;
            }

            if (!LoadoutChangeCodec.TryRead(bytes, ItemContent.Active, out var change))
            {
                Debug.LogError("[Inventory] a loadout change did not decode; are server and client the same build?");
                return;
            }

            // Late = the owner already predicted that tick without it; the replays of the next reconcile put it right.
            var late = _ammoHistory.OnChange(change);
            _predictionStats?.Weapon.ReportLoadoutChange(late);
            _changeWatch?.Arrived(change, late, TimeManager.LocalTick);
        }

        /// <summary>Bots only (<see cref="LoadoutChangeWatch"/>): on every reconcile, before it is applied.</summary>
        private void WatchChanges(uint tick, in MotorState predicted, in MotorState reconciled)
        {
            if (IsDeadView)
            {
                _changeWatch.Reset();
                return;
            }

            _changeWatch.Reconciled(tick, predicted.Weapon.Slot == reconciled.Weapon.Slot &&
                                          predicted.Weapon.Magazine == reconciled.Weapon.Magazine, TimeManager.LocalTick);
            var content = ItemContent.Active;
            var same = true;
            for (var slot = 0; content != null && slot < 4; slot++)
            {
                var item = ClientInventory.Local.Equipment[slot];
                var weapon = item.IsEmpty ? -1 : content.WeaponOf(item.Item);
                same &= weapon == _loadout.WeaponIndexAt(slot) && (weapon < 0 || item.Parts.Packed == _loadout.Get(slot).Parts);
            }

            _changeWatch.Compared(same, TimeManager.LocalTick);
        }

        // ------------------------------------------------------------------ spawn

        /// <summary>Server, before the spawn message is written: the character with its items.</summary>
        private void AddToInventory()
        {
            _lastInputTick = 0u;
            _clientId = Owner.IsValid ? Owner.ClientId : -1;
            _carried.Value = NothingCarried;
            _worn.Value = WornItems.Unknown;
            _carriedParts.Value = null;
            Array.Clear(_serverParts, 0, _serverParts.Length);
            _spawnLoadout.Value = null;
            _state.Position = transform.position; // the spawn state is built after this; items may have to go to the ground here
            _items = null;
            _inventory = FishNetInventory.Server;
            if (_inventory != null)
            {
                _items = _inventory.AddPlayer(this, _kitOverride, out var spawn);
                _spawnLoadout.Value = spawn;
            }
        }

        private void RemoveFromInventory()
        {
            _inventory?.RemovePlayer(this);
            _inventory = null;
            _items = null;
        }

        /// <summary>The loadout the server's items gave. False when there is none: the starter kit is used as it is.</summary>
        private bool TryReadSpawnLoadout(out WeaponLoadout loadout, out WeaponState weapon)
        {
            loadout = default;
            weapon = default;
            var bytes = _spawnLoadout.Value;
            if (bytes == null || bytes.Length == 0)
            {
                return false;
            }

            if (LoadoutChangeCodec.TryReadSpawn(bytes, ItemContent.Active, out weapon, out loadout))
            {
                return true;
            }

            Debug.LogError("[Inventory] the spawn loadout did not decode; are server and client the same build?");
            return false;
        }

        // ------------------------------------------------------------------ leaving (ADR 007 Q7)

        /// <summary>Server: its client left and it stands in the world a little longer.</summary>
        private bool IsAbandoned => IsServerStarted && !Owner.IsValid;

        private void StandAbandoned()
        {
            var input = PlayerMotorSimulation.FallbackInput(_lastKnownInput, _state, LostInputFallback.Stand, int.MaxValue, _settings);
            _state = PlayerMotorSimulation.Step(_state, input, (float)TimeManager.TickDelta, _settings, _body, ServerSeparationPush(),
                _loadout, inputReceived: false, alive: !IsDeadView, out _);
        }

        /// <summary>What hangs on the body, by slot: a remote player's from the server, else from its loadout.</summary>
        private int CarriedAt(int slot)
        {
            if (!_isRemoteView)
            {
                return IsDeadView ? -1 : _loadout.WeaponIndexAt(slot);
            }

            var weapon = (int)(_carried.Value >> (8 * slot) & 255u);
            return weapon == 255 ? -1 : weapon;
        }
    }
}
