using System;
using System.Collections.Generic;
using Game.Inventory;
using Game.Net;
using Game.Net.Combat;
using UnityEngine;

namespace Game.Admin
{
    /// <summary>What the admin rules need from the rest of the server. The adapter answers it; tests use a small fake world.</summary>
    public interface IAdminWorld
    {
        /// <summary>False when it has no body right now.</summary>
        bool TryGetBody(PlayerRecord player, out AdminBody body);

        bool Heal(PlayerRecord player);

        /// <summary>The highest ground at a place, where a player can stand and does not drown.</summary>
        bool TryGround(float x, float z, out Vector3 feet);

        /// <summary>Room for one more beside somebody: on the same floor, not through a wall, not under water.</summary>
        bool TryBeside(Vector3 feet, out Vector3 place);

        /// <summary>Where this player would come into the world.</summary>
        Vector3 StartOf(PlayerRecord player);

        /// <summary>Below the world, with nothing to stand on any more.</summary>
        bool IsFalling(Vector3 feet);

        bool Teleport(PlayerRecord player, Vector3 feet);

        bool HasZombies { get; }

        /// <summary>One zombie of a type. False = no such type, no room, or a safe zone.</summary>
        bool TrySpawnZombie(int kind, Vector3 feet, float yaw);

        /// <summary>Null = no such type.</summary>
        string ZombieName(int kind);

        bool DropCrate(PlayerRecord player, AdminCrate crate);

        void Kick(int clientId);

        /// <summary>Changes a setting of this server's world (ADR 044).</summary>
        /// <param name="what">For the log, when it was done.</param>
        WorldSettingResult SetWorld(in WorldSettingRequest request, out string what);

        /// <summary>What was counted about the players (ADR 042); null = nothing counts here.</summary>
        IShooterRecords Records { get; }

        /// <summary>Takes the living zombies near a place away, except the guards of missions. Returns how many.</summary>
        int RemoveZombies(Vector3 place, float metres);

        /// <summary>The id of an item by its place in the catalog. Null = no such item.</summary>
        /// <param name="stack">How many of it fit into one slot.</param>
        string ItemId(int item, out int stack);

        /// <summary>What the player carries right now. False = nobody knows.</summary>
        bool TryLook(PlayerRecord player, List<CarriedItem> into);

        /// <summary>What <see cref="TryRestart"/> would say now.</summary>
        RestartAnswer MayRestart();

        /// <summary>The server ends in so many seconds and its container starts it again. The countdown belongs to no admin.</summary>
        RestartAnswer TryRestart(float seconds);

        /// <summary>False = there was no countdown.</summary>
        bool StopRestart();

        /// <summary>False = no restart is planned. 0 seconds = now, or as soon as everything can be stored.</summary>
        bool TryGetRestart(out float secondsLeft);
    }

    /// <summary>
    /// The rules of the admin panel (ADR 017). It decides alone who may do what: the sender is only ever found by its
    /// connection, in the server's own list. Only in server builds and the editor, see <see cref="AdminServerFactory"/>.
    /// Main thread only.
    /// </summary>
    public interface IAdminServer : IDamageRule
    {
        /// <param name="api">Asked at each use; null = this server has no accounts.</param>
        void Begin(IAdminWorld world, PlayerDirectory players, AdminCrates crates, Func<IRunApi> api);

        /// <summary>The server has stopped.</summary>
        void End();

        /// <summary>A request came in over this connection. What it may do happens in the next <see cref="Tick"/>.</summary>
        void Receive(int clientId, in AdminRequest request);

        /// <summary>The connection has ended; its number will be somebody else's.</summary>
        void Forget(int clientId);

        /// <summary>Once per tick, where players may be moved (<c>FishNetSession.ServerBeforeStates</c>).</summary>
        void Tick(uint tick);

        /// <summary>Fills what this client has to hear. False when there is nothing, and always for who is not an admin.</summary>
        bool Compose(int clientId, AdminMessage message);

        /// <summary>
        /// What this player, an admin or not, has to hear now: lines for everybody, and the countdown to a restart once. Asked
        /// for every player after each <see cref="Tick"/>.
        /// </summary>
        /// <param name="into">The caller's; emptied first.</param>
        void ComposeNews(int clientId, List<ServerNews> into);
    }

    public static class AdminServerFactory
    {
        public const string TypeName = "Game.Admin.Server.AdminServer, Game.Admin.Server";

        /// <summary>Null in client builds.</summary>
        public static IAdminServer Create()
        {
            var type = Type.GetType(TypeName, throwOnError: false);
            return type != null ? (IAdminServer)Activator.CreateInstance(type) : null;
        }
    }
}
