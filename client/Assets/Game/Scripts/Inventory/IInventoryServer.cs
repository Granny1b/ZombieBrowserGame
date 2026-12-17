using System;
using System.Text;
using Game.Net;
using Game.Net.Combat;
using UnityEngine;

namespace Game.Inventory
{
    /// <summary>
    /// One player object as the inventory server sees it. The netcode adapter implements it on the player's motor.
    /// </summary>
    public interface IInventoryPlayer
    {
        /// <summary>The client whose object this is; stays the same after the client left (ADR 007 Q7).</summary>
        int ClientId { get; }

        bool IsAlive { get; }
        Vector3 Feet { get; }
        Vector3 Eye { get; }
        float Yaw { get; }

        /// <summary>The weapon step's values on the server right now.</summary>
        void ReadWeapons(out WeaponState weapon, out WeaponLoadout loadout);

        /// <summary>
        /// The input tick from which a <see cref="LoadoutChange"/> that is sent now reaches the owner before it predicts that
        /// tick. False before the player's first input.
        /// </summary>
        bool TryGetChangeTick(out uint tick);

        /// <summary>To the owner, reliable (<see cref="LoadoutChangeCodec"/>). A host's own player needs none.</summary>
        void SendLoadoutChange(byte[] change);

        /// <summary>To the owner, reliable: the magazine a weapon had when a loadout change moved it out of the hands.</summary>
        void SendMagazine(uint tick, int slot, in WeaponSlotLoadout entry);

        /// <summary>What everybody sees on the body: four weapon indexes, 255 = none, primary in the low byte.</summary>
        void SetCarried(uint weapons);
    }

    /// <summary>The items behind one player's weapons, called by its weapon step on the server.</summary>
    public interface IPlayerItems
    {
        /// <summary>Before the step of an input tick: changes whose own tick was skipped (a lost input).</summary>
        void BeforeStep(uint inputTick, ref WeaponState weapon, ref WeaponLoadout loadout);

        /// <summary>After the step: rounds move between items, then the changes for this tick apply.</summary>
        void AfterStep(uint inputTick, in WeaponStepResult step, in WeaponState before, ref WeaponState weapon,
            ref WeaponLoadout loadout);
    }

    /// <summary>
    /// The inventory of a running match (ADR 007 round 2). The implementation is in a server-only assembly and no client
    /// build has it; the adapter makes one through <see cref="InventoryServerFactory"/>.
    /// </summary>
    public interface IInventoryServer
    {
        void Begin(ItemContent content, InventoryLaunchOptions options);

        /// <summary>
        /// A new character with the starter kit, before its object spawns. <paramref name="spawn"/> is its first loadout for
        /// <see cref="LoadoutChangeCodec.TryReadSpawn"/>. <paramref name="kitWeapon"/> (dev) is a weapon index or -1.
        /// </summary>
        IPlayerItems AddPlayer(IInventoryPlayer player, int kitWeapon, out byte[] spawn);

        /// <summary>The player died: everything it carried is on a body from now on.</summary>
        void OnDied(IInventoryPlayer player);

        /// <summary>What the player wears on <paramref name="region"/> stops this share of a hit, permille.</summary>
        int ArmorPermille(IInventoryPlayer player, HitboxRegion region);

        /// <summary>It stopped this much of one: worn armor lasts as many health points as its durability.</summary>
        void WearArmor(IInventoryPlayer player, HitboxRegion region, int centiHp);

        /// <summary>The object goes. What it still carries leaves the match with it.</summary>
        void RemovePlayer(IInventoryPlayer player);

        void Receive(int clientId, in InventoryRequest request);

        /// <summary>Once per server tick, after the players moved.</summary>
        void Tick(uint tick);

        /// <summary>This tick's news for a client. False when there is none.</summary>
        bool Compose(int clientId, InventoryMessage message);

        /// <summary>After every client was composed.</summary>
        void EndTick();

        void ForgetClient(int clientId);

        void AppendJson(StringBuilder json);
    }

    public static class InventoryServerFactory
    {
        public const string TypeName = "Game.Inventory.Match.InventoryServer, Game.Inventory.Match";

        /// <summary>Null in a client build.</summary>
        public static IInventoryServer Create()
        {
            var type = Type.GetType(TypeName);
            return type != null ? (IInventoryServer)Activator.CreateInstance(type) : null;
        }
    }
}
