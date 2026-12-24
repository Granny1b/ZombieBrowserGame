using System;
using System.Collections.Generic;
using System.Text;
using Game.Contracts.GameServer;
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
        int HealthCentiHp { get; }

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

        /// <summary>The parts on those four weapons (<see cref="FittedParts"/>), for everybody. The array is used again.</summary>
        void SetCarriedParts(ulong[] parts);

        /// <summary>What everybody sees worn: helmet, armour and backpack (<see cref="WornItems.Pack"/>).</summary>
        void SetWorn(uint worn);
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
        /// <param name="saving">Null = nothing is saved.</param>
        void Begin(ItemContent content, InventoryLaunchOptions options, SaveOptions saving = null);

        // ---- Saved characters (ADR 011). Without them everybody may join and spawn.

        SaveStatus Saving { get; }

        /// <summary>What happens now is stored at once: only then may the server end on purpose (ADR 045).</summary>
        bool IsStoring { get; }

        /// <summary>
        /// A client brings its ticket. The answer comes at once or much later; not at all after <see cref="ForgetClient"/>.
        /// </summary>
        /// <param name="page">The same for every connection of one browser tab or program.</param>
        /// <param name="automatic">It comes back by itself, so it takes its character from no other page.</param>
        void Join(int clientId, string ticket, ulong page, bool automatic, Action<JoinRefusal> answer);

        /// <summary>The server wants this client to go.</summary>
        Action<int, JoinRefusal> SendAway { get; set; }

        /// <summary>Who this client plays, once it was let in. False when nothing is saved.</summary>
        bool TryGetIdentity(int clientId, out PlayerIdentity who);

        /// <summary>False when the client lost its character to another connection meanwhile.</summary>
        bool MaySpawn(int clientId);

        /// <summary>The object its character has in the world already, alive or dead: despawn it before the new one.</summary>
        IInventoryPlayer StandingBody(int clientId);

        /// <summary>The saved character this client plays. Empty on a server that does not save, or before it is in.</summary>
        Guid CharacterOf(int clientId);

        /// <summary>
        /// A crate with new items in front of a player, for anybody to open (ADR 013). It is gone when it is empty or after
        /// ten minutes. False and no crate when one of the items does not exist.
        /// </summary>
        bool DropCrate(IInventoryPlayer player, IReadOnlyList<(string ItemId, int Amount)> items);

        /// <summary>
        /// The same, for the end of a mission (ADR 039): how far the player's character is after it is saved in one operation
        /// with the crate, so after a crash there are both or neither.
        /// </summary>
        /// <param name="isSaved">The same as the answer of <see cref="SaveMission"/>.</param>
        bool DropCrate(IInventoryPlayer player, IReadOnlyList<(string ItemId, int Amount)> items, MissionProgressDto after, out bool isSaved)
        {
            isSaved = false;
            return DropCrate(player, items);
        }

        /// <summary>
        /// How far a saved character is with a mission now (ADR 039). False when it is not saved: this server saves nothing, or
        /// its API does not keep missions.
        /// </summary>
        bool SaveMission(Guid character, MissionProgressDto progress) => false;

        /// <summary>
        /// The missions this client's character came with (ADR 039), once per visit. Null when they were taken already, or
        /// when nobody knows them: then what the server remembers counts.
        /// </summary>
        MissionProgressDto[] TakeMissions(int clientId) => null;

        /// <summary>
        /// What a player carries right now, for an admin who looks (ADR 045): worn first, then the backpack, empty slots left
        /// out. Nobody else notices. A dead one carries nothing: its things are on the body.
        /// </summary>
        /// <param name="into">The caller's; emptied first.</param>
        /// <returns>False = this server does not know the player.</returns>
        bool TryLook(IInventoryPlayer player, List<CarriedItem> into)
        {
            into.Clear();
            return false;
        }

        /// <summary>Where its character was and how it did. False: a new life, at a spawn point.</summary>
        bool TryGetPlace(int clientId, out Vector3 feet, out float yaw, out int healthCentiHp);

        /// <summary>
        /// Food and water (per mille, 0 to 1000) and bleeding its character had when it was saved or its last body went
        /// (ADR 023 S8). False: a new life's (full, not bleeding), also on a server that does not save, after a death and
        /// from an API that is older than the needs.
        /// </summary>
        bool TryGetNeeds(int clientId, out int food, out int water, out bool bleeding);

        /// <summary>
        /// How a saved character is now, asked for every checkpoint and when its body goes (ADR 023 S8). Set by the survival
        /// feature; null, or false from it, saves no needs and the API keeps what it has.
        /// </summary>
        SavedNeedsSource NeedsSource { get; set; }

        /// <summary>
        /// The process ends: call it again and again, after the player objects are gone, until everything is stored (true).
        /// </summary>
        bool Stop();

        /// <summary>The server has stopped.</summary>
        void End();

        /// <summary>
        /// The client's character with its items, or a new one with the starter kit, before its object spawns. <paramref name="spawn"/> is its first loadout for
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

        /// <summary>Journal entries the API has not stored yet (ADR 036); 0 when nothing is saved.</summary>
        int SavesWaiting => 0;

        void AppendJson(StringBuilder json);
    }

    /// <summary>
    /// Food and water (per mille, 0 to 1000) and bleeding of a saved character right now (ADR 023 S8). False: not known, so
    /// none are saved. Called on the server's main thread, at most once a minute per character and when a body goes.
    /// </summary>
    public delegate bool SavedNeedsSource(Guid character, out int food, out int water, out bool bleeding);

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
