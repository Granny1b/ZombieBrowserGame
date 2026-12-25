using Game.Net.Combat;
using UnityEngine;

namespace Game.Net
{
    /// <summary>
    /// Entity ids of crowd members (zombies; ADR 006 Z1). They share the hitbox history and the damage events with
    /// players, whose ids are network object ids of at most 16 bits, so a crowd id can never be a player's.
    /// </summary>
    public static class CrowdIds
    {
        public const int First = 1 << 16;

        public static bool IsCrowd(int entityId) => entityId >= First;

        public static int ToEntity(int index) => First + index;

        public static int ToIndex(int entityId) => entityId - First;
    }

    /// <summary>
    /// One crowd member for as long as it lives. Places in the crowd are used again, so an entity id alone may mean another one a
    /// minute later: <see cref="Generation"/> tells them apart. The default value is nobody.
    /// </summary>
    public readonly struct CrowdHandle : System.IEquatable<CrowdHandle>
    {
        public readonly int EntityId;

        /// <summary>From 1 on; 0 is nobody.</summary>
        public readonly uint Generation;

        public CrowdHandle(int entityId, uint generation)
        {
            EntityId = entityId;
            Generation = generation;
        }

        public bool IsNobody => Generation == 0;

        public bool Equals(CrowdHandle other) => EntityId == other.EntityId && Generation == other.Generation;

        public override bool Equals(object obj) => obj is CrowdHandle other && Equals(other);

        public override int GetHashCode() => unchecked(EntityId * 397 ^ (int)Generation);
    }

    /// <summary>Server: the crowd as the shared combat code and the session's tick loop see it. Implemented by the adapter.</summary>
    public interface ICrowdServer
    {
        /// <summary>
        /// Once per tick, after projectiles flew and before the players' damage is applied: applies the tick's hits on the
        /// crowd, steps it, records its poses for lag compensation, hands attacks on players to the damage service and
        /// sends its state.
        /// </summary>
        void Tick(uint serverTick);

        /// <summary>How many live now. New members of this interface get a body here, so other crowds keep compiling.</summary>
        int Alive => 0;

        /// <summary>
        /// Puts one more of a type somewhere, e.g. <c>zombie.infected</c>. False when there is no room in the crowd, no ground,
        /// no such type, or the place is in a safe zone. It counts like any other, so the server replaces fewer dead ones meanwhile.
        /// </summary>
        bool TrySpawn(string zombieId, Vector3 feet, float yaw, out int entityId);

        /// <summary>
        /// Puts one more of a type on walkable ground between <paramref name="nearest"/> and <paramref name="farthest"/> metres
        /// from a place, where no player sees it appear and outside safe zones. It counts in the total, and no zone refills it when
        /// it is dead. False, with nobody as the handle, when there is no such spot or no room now: ask again later.
        /// </summary>
        bool TrySpawnGuard(string zombieId, Vector3 place, float nearest, float farthest, out CrowdHandle guard)
        {
            guard = default;
            return false;
        }

        /// <summary>Whether this very crowd member still lives; false for nobody and when its place was given to another one.</summary>
        bool Lives(CrowdHandle member) => false;

        /// <summary>
        /// Takes the living ones within <paramref name="metres"/> of a place out of the world: no corpse, no loot, no kill for
        /// anybody. Guards of missions stay (<see cref="TrySpawnGuard"/>). Returns how many; new ones come as after a death.
        /// </summary>
        int RemoveNear(Vector3 place, float metres) => 0;

        /// <summary>Whether a living crowd member is within <paramref name="metres"/> of a place.</summary>
        bool AnyNear(Vector3 place, float metres);

        /// <summary>Metres to the nearest living crowd member, infinite without one.</summary>
        float NearestTo(Vector3 place) => float.PositiveInfinity;

        /// <summary>Whether <paramref name="clientId"/> was sent this crowd member for <paramref name="view"/> (and it lived).</summary>
        bool CanHit(int clientId, int entityId, ViewTime view);

        /// <summary>Whether it is dead at a tick that view blends (a kept request must fly through it).</summary>
        bool IsDeadAt(int entityId, ViewTime view);

        /// <summary>Something loud at a place on the ground that is not a shot (ADR 013). Heard in the next tick.</summary>
        /// <param name="entityId">Who makes it.</param>
        void MakeNoise(int entityId, Vector3 place, float metres);

        /// <summary>A JSON object for the server stats line; the times in it start over.</summary>
        void AppendJson(System.Text.StringBuilder json);

        /// <summary>For the client's entry in the stats line: <c>,"zombies":{...}</c>, or nothing when it was sent none.</summary>
        void AppendClientJson(int clientId, System.Text.StringBuilder json);
    }

    /// <summary>Client: the crowd as drawn this frame (aim, hit claims, bots). Implemented by the adapter.</summary>
    public interface ICrowdView
    {
        /// <summary>At least one crowd member (a corpse included) is drawn, so <c>FishNetRemoteView.Current</c> is what the player sees.</summary>
        bool AnyDrawn { get; }

        /// <summary>The earliest tick at which a present member may be drawn; <see cref="uint.MaxValue"/> without any.</summary>
        uint EarliestEnterTick { get; }

        /// <summary>The nearest drawn crowd member along the ray, and the pose it is drawn at.</summary>
        bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out HitboxHit hit, out HitboxPose pose);

        /// <summary>Whether a drawn member that can be hit has its feet within <paramref name="metres"/> of a place.</summary>
        bool AnyWithin(Vector3 place, float metres);

        /// <summary>The owner's own shot met a drawn member at <paramref name="point"/>: visual only, at once.</summary>
        void OwnShot(int entityId, Vector3 point, Vector3 direction);

        /// <summary>Bots: a point on a present part of the nearest drawn crowd member; the part changes with <paramref name="choice"/>.</summary>
        bool TryGetBotTarget(Vector3 eye, int choice, out Vector3 point);
    }

    /// <summary>Where shared netcode finds the crowd. Null without one, so a game without zombies is unchanged.</summary>
    public static class CrowdServices
    {
        public static ICrowdServer Server { get; set; }
        public static ICrowdView View { get; set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Server = null;
            View = null;
        }
    }

    /// <summary>Sends each hit to the service that owns the victim: the crowd's, or the players' damage service.</summary>
    public sealed class ShotResultRouter : IShotResultSink
    {
        private readonly IShotResultSink _players;
        private readonly IShotResultSink _crowd;

        public ShotResultRouter(IShotResultSink players, IShotResultSink crowd)
        {
            _players = players;
            _crowd = crowd;
        }

        public void OnShotResolved(in FireSubmission submission, in FireResult result)
        {
            _players?.OnShotResolved(submission, result);
            _crowd?.OnShotResolved(submission, result);
        }

        public void OnHit(in ShotHit hit, in WeaponSettings weapon) =>
            (CrowdIds.IsCrowd(hit.VictimId) ? _crowd : _players)?.OnHit(hit, weapon);
    }
}
