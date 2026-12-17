using System.Collections.Generic;
using Game.Inventory.Server;
using Game.Net;
using UnityEngine;

namespace Game.Inventory.Match
{
    /// <summary>
    /// The chests in the safe zones (ADR 020 Z4). A chest holds nothing and is the same for everybody: it opens the stash of
    /// whoever asks, which is a container of that character (<see cref="CharacterInventory.Stash"/>) and never anybody else's.
    /// </summary>
    public sealed partial class InventoryServer
    {
        /// <summary>The slots of a stash on a server that saves nothing. It is gone with the player's body.</summary>
        private const int UnsavedStashSlots = 200;

        private int _chests;

        /// <summary>What one client has open, from when it was opened until it is closed. Opening it again makes a new one.</summary>
        private sealed class Opening
        {
            private readonly Dictionary<int, StashLock> _locks;

            public Opening(GroundThing thing, int container, Dictionary<int, StashLock> locks = null)
            {
                Thing = thing;
                Container = container;
                _locks = locks;
            }

            /// <summary>The body, crate or chest.</summary>
            public GroundThing Thing { get; }

            /// <summary>Where the things are: for a chest, the stash of the player who opened it.</summary>
            public int Container { get; }

            public uint Handle => Thing.Handle;

            public bool IsStash => Thing.Kind == GroundKind.Stash;

            public StashLock LockOf(int slot) => _locks != null && _locks.TryGetValue(slot, out var why) ? why : StashLock.None;
        }

        private void AddChests()
        {
            foreach (var chest in Object.FindObjectsByType<StashChest>(FindObjectsSortMode.None))
            {
                if (!MapInfo.IsSafe(chest.Place))
                {
                    Debug.LogError($"{LogTag} the chest {chest.name} is not in a safe zone. Nobody can open it.");
                }

                AddChest(chest.Place);
            }
        }

        internal uint AddChest(Vector3 place)
        {
            var thing = new GroundThing { Handle = ++_lastHandle, Kind = GroundKind.Stash, Position = place };
            _ground.Add(thing);
            _chests++;
            return thing.Handle;
        }

        private InventoryReply OpenStash(Client client, Character character, GroundThing chest)
        {
            var stash = character.Items.Stash;
            if (stash == null)
            {
                return InventoryReply.StashClosed;
            }

            if (client.Open != null && client.Open.Thing == chest)
            {
                return MayUse(character, client.Open); // it has been told everything: not again for every press of a key
            }

            var locks = new Dictionary<int, StashLock>();
            if (character.Session != null)
            {
                foreach (var held in character.Session.HeldBack)
                {
                    locks[held.Slot] = held.Reason switch
                    {
                        HeldBackReason.UnknownItem => StashLock.NeedsUpdate,
                        HeldBackReason.NoRoomToRepair => StashLock.NeedsRoom,
                        _ => StashLock.Broken,
                    };
                }
            }

            var opening = new Opening(chest, stash.Items.Id, locks);
            var mayUse = MayUse(character, opening);
            if (mayUse != InventoryReply.Done)
            {
                return mayUse;
            }

            ShowOpening(client, opening);
            for (var slot = 0; slot < stash.Items.SlotCount; slot++)
            {
                if (!stash.Items[slot].IsEmpty || opening.LockOf(slot) != StashLock.None)
                {
                    client.OpenDirty.Add(slot);
                }
            }

            return InventoryReply.Done;
        }

        private static void ShowOpening(Client client, Opening opening)
        {
            client.Open = opening;
            client.OpenChanged = client.OpenReset = true;
            client.OpenDirty.Clear();
        }

        private static bool IsOpenStash(Client client, int container) =>
            client.Open != null && client.Open.IsStash && client.Open.Container == container;

        /// <summary>In reach, and for the stash also in a safe zone while things are being saved.</summary>
        private InventoryReply MayUse(Character character, Opening open) =>
            !InReach(character.Player, open.Thing.Position) ? InventoryReply.TooFar
            : open.IsStash ? MayUseStash(character) : InventoryReply.Done;

        private InventoryReply MayUseStash(Character character) =>
            !MapInfo.IsSafe(character.Player.Feet) ? InventoryReply.NotInSafeZone
            : Saving == SaveStatus.Stalled || Saving == SaveStatus.Failed ? InventoryReply.StashClosed
            : InventoryReply.Done;

        /// <summary>For a request that had to wait for its weapon change: everything that was checked when it came.</summary>
        private InventoryReply StillOpen(Client client, Character character, Opening open)
        {
            if (character.Dead || !character.Player.IsAlive)
            {
                return InventoryReply.Dead;
            }

            // Walking off with a body open ends at the next tick; the stash also ends at the zone's edge.
            var mayUse = open.IsStash ? MayUse(character, open) : InventoryReply.Done;
            return mayUse != InventoryReply.Done ? mayUse : client.Open != open ? InventoryReply.NotOpen : InventoryReply.Done;
        }

        private bool MustClose(Character character, Opening open) =>
            (open.Thing.Position - character.Player.Feet).magnitude > InventoryReach.Metres + 0.3f ||
            open.IsStash && MayUseStash(character) != InventoryReply.Done;

        /// <summary>Nothing is saved here: what is in the stash of a new character ends with it, like everything else of it.</summary>
        private void RemoveUnsaved(Character character)
        {
            if (!character.Items.Equipment.IsEmpty || !character.Items.Backpack.IsEmpty)
            {
                Debug.LogError($"{LogTag} character {character.Id} still has items. They stay on record.");
                return;
            }

            ForgetHandles(character.Items);
            _world.UnloadCharacter(character.Id);
        }
    }
}
