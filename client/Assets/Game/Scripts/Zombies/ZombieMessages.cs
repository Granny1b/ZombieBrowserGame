using System.Collections.Generic;
using Game.Net;
using Game.Net.Combat;
using UnityEngine;

namespace Game.Zombies
{
    public enum ZombieEventKind : byte
    {
        /// <summary>
        /// A hit that only wounds: a blood burst at the part. With <see cref="ZombieEvent.Data"/> 1 the helmet stopped it
        /// and holds: sparks, no blood.
        /// </summary>
        Hit = 0,
        Sever = 1,

        /// <summary>An attack starts; <see cref="ZombieEvent.Data"/> picks the animation.</summary>
        Attack = 2,
        Death = 3,

        /// <summary>A shot was stopped by the helmet, which comes off: from now on the head is bare.</summary>
        HelmetLost = 4,
    }

    /// <summary>Something that happened to a zombie in a tick; drawn when the client's view reaches that tick.</summary>
    public struct ZombieEvent
    {
        public int Index;
        public ZombieEventKind Kind;
        public ZombiePart Part;

        /// <summary>Where the hit came from, world yaw in 256 steps.</summary>
        public byte Direction;

        /// <summary>Attack: the ordinal of the attack (bit 7 = prefers the left hand). Hit: 1 = the helmet stopped it.</summary>
        public byte Data;

        /// <summary>This client's own shot: it already showed the puff.</summary>
        public bool Own;

        public uint Tick;

        /// <summary>Server only: who shot (-1 = nobody).</summary>
        public int ShooterClientId;
    }

    /// <summary>A zombie comes into a client's set: everything needed to draw it, without any effect.</summary>
    public struct ZombieEnter
    {
        public int Index;
        public byte Definition;
        public uint Outfit;
        public LimbLoss Loss;
        public bool Dead;

        /// <summary>Its type has a helmet, but this one lost it.</summary>
        public bool HelmetLost;
        public ZombieKey From;
        public ZombieKey To;
    }

    /// <summary>
    /// The next keyframe of a zombie in the set: a step from its last one. The channel is reliable and ordered and every
    /// client in range gets every keyframe, so both sides add the same whole grid steps and cannot drift apart.
    /// </summary>
    public struct ZombieMove
    {
        public int Index;
        public Vector3Int Step;

        /// <summary>It faces as before: <see cref="Yaw"/> is not sent (and is 0).</summary>
        public bool KeepsYaw;
        public byte Yaw;
        public ZombieKeyFlags Flags;

        public ZombieKey Apply(in ZombieKey last, uint messageTick) => new ZombieKey
        {
            Tick = messageTick + (uint)ZombieKey.Interval(Flags), Feet = last.Feet + Step, Yaw = KeepsYaw ? last.Yaw : Yaw, Flags = Flags,
        };
    }

    /// <summary>To the shooter: its shot hurt a zombie (the hit marker).</summary>
    public struct ZombieConfirm
    {
        public int Index;
        public HitboxRegion Region;
        public bool Killed;

        /// <summary>The helmet stopped it.</summary>
        public bool Blocked;
        public int DamageCentiHp;
    }

    /// <summary>
    /// One tick of the crowd for one client (reliable and ordered, so "not mentioned" means "unchanged"). Applied in the
    /// order of the fields. Buffers are reused.
    /// </summary>
    public sealed class ZombieMessage
    {
        public uint Tick;
        public readonly List<int> Leaves = new List<int>(16);
        public readonly List<ZombieEnter> Enters = new List<ZombieEnter>(16);

        /// <summary>In the order of their index, each at most once: the wire has only the gaps.</summary>
        public readonly List<ZombieMove> Moves = new List<ZombieMove>(64);
        public readonly List<ZombieEvent> Events = new List<ZombieEvent>(32);
        public readonly List<ZombieConfirm> Confirms = new List<ZombieConfirm>(8);

        public bool IsEmpty => Leaves.Count + Enters.Count + Moves.Count + Events.Count + Confirms.Count == 0;

        public void Clear()
        {
            Tick = 0;
            Leaves.Clear();
            Enters.Clear();
            Moves.Clear();
            Events.Clear();
            Confirms.Clear();
        }
    }

    /// <summary>A player as the zombies see it.</summary>
    public struct ZombiePrey
    {
        public int EntityId;
        public Vector3 Feet;
        public bool Crouched;

        /// <summary>It sprinted in this tick: zombies within their <see cref="ZombieSettings.SprintHeardCm"/> hear it.</summary>
        public bool Sprinting;

        /// <summary>It is there and sees them, but they do not notice it (<see cref="DamageRules.IsPrey"/>).</summary>
        public bool Ignored;
    }

    public struct ZombieServerStats
    {
        public int Alive;

        /// <summary>Of the living: not asleep (ADR 025).</summary>
        public int Awake;
        public int Corpses;
        public int Spawned;
        public int Deaths;
        public int Hits;
        public int Severed;
        public int HelmetHits;
        public int HelmetsLost;
        public int HitsOnGone;
        public int AttacksStarted;
        public int AttacksLanded;

        /// <summary>Times a zombie that was hearing nothing began to hear a sprinting player (again after each time it went to look).</summary>
        public long SprintHeard;
        public long Enters;
        public long Moves;
        public long Events;
        public long DamageCentiHp;

        /// <summary>Decisions made, ways asked for, and decisions that wanted a way when the tick's were used up.</summary>
        public long Decisions;
        public long PathSearches;
        public long PathsWaited;

        /// <summary>Times it was looked up whether one can walk straight on (the answer is kept for a while).</summary>
        public long StraightChecks;

        /// <summary>Times a client's set was worked out, and how many of those had more zombies in reach than it may have.</summary>
        public long SetUpdates;
        public long SetsCapped;

        /// <summary>Zombies in reach that the limit left out, summed over <see cref="SetsCapped"/>.</summary>
        public long BeyondCap;

        /// <summary>Zombies sent because of a scope, summed over <see cref="SetUpdates"/>.</summary>
        public long Scoped;

        /// <summary>Times one more was to enter than <see cref="ZombieCrowdRules.MaxEntersPerUpdate"/> allows.</summary>
        public long EntersWaited;
    }

    /// <summary>One client's part of the crowd, since the last time it was asked for.</summary>
    public struct ZombieClientStats
    {
        /// <summary>Zombies it has now.</summary>
        public int Set;

        /// <summary>Zombies in reach at the last update, the ones beyond the limit included.</summary>
        public int InReach;
        public int Updates;
        public int Capped;
    }

    /// <summary>
    /// The server's whole crowd (ADR 006): simulation, limb damage and who may see what. Implemented by the server-only
    /// assembly and created by type name, so client builds never contain it; the netcode adapter only calls this interface.
    /// </summary>
    public interface IZombieServer : IShotResultSink
    {
        ZombieServerStats Stats { get; }

        /// <summary>Living zombies, now.</summary>
        int Alive { get; }

        /// <summary>What the parts of the tick cost. The adapter adds its own phases and ends the tick.</summary>
        ZombieTimings Timings { get; }

        /// <summary>Forgets everything and starts a crowd of at most <paramref name="capacity"/> bodies.</summary>
        void Begin(ZombieDefinition[] definitions, int capacity, uint seed, in ZombieCrowdRules rules);

        bool TrySpawn(int definition, Vector3 feet, float yaw, uint tick, out int index);

        /// <summary>Whether the level has ground and room for a body there and, where it has paths, one can walk there. After <see cref="Begin"/>.</summary>
        bool CanStand(Vector3 feet);

        /// <summary>The place nearest to one, within a few metres or on the ground above or below it, where a zombie can stand.</summary>
        bool TryStandNear(Vector3 wanted, out Vector3 feet);

        /// <summary>
        /// Whether a zombie can walk from one place to another in at most <paramref name="longest"/> metres. The way ends as near to
        /// it as one can walk. On a level without paths nobody knows, and the answer is yes.
        /// </summary>
        bool TryWay(Vector3 from, Vector3 to, float longest, out Vector3 end);

        /// <summary>Where it walks to and about when it has nothing else to do. A new one stays where it appeared.</summary>
        void SetHome(int index, Vector3 home);

        /// <summary>It guards a mission's station: <see cref="RemoveNear"/> leaves it. A new one guards nothing.</summary>
        void SetGuard(int index);

        /// <summary>Tells the lives of one index apart (<see cref="CrowdHandle"/>); 0 when nobody lives there.</summary>
        uint GenerationOf(int index);

        /// <summary>Says which zone of the map's layout one belongs to (ADR 032). A new one belongs to none.</summary>
        void SetZone(int index, int zone);

        /// <summary>Counts the living ones of each zone into <paramref name="alive"/>.</summary>
        void CountZones(int[] alive);

        /// <summary>One server tick: damage, movement and attacks, then the poses into <paramref name="history"/>.</summary>
        void Step(uint tick, List<ZombiePrey> players, IHitValidationService history, IShotResultSink playerDamage);

        /// <summary>Fills what one client has to hear of this tick. False when it has no zombie and nothing to hear.</summary>
        /// <param name="sight">What its player sees through a scope (ADR 038).</param>
        bool Compose(int clientId, Vector3 position, uint tick, ZombieMessage message, in ScopeSight sight = default);

        void ForgetClient(int clientId);

        /// <summary>False when the client never got a message. The counts start over.</summary>
        bool TakeClientStats(int clientId, out ZombieClientStats stats);

        /// <summary>
        /// Something loud at a place on the ground that is not a shot. A normal zombie hears it within <paramref name="metres"/>,
        /// one with better ears (<see cref="ZombieSettings.HearingPermille"/>) further.
        /// </summary>
        void MakeNoise(int entityId, Vector3 place, float metres);

        /// <summary>Whether a living zombie is within <paramref name="metres"/> of a place.</summary>
        bool AnyNear(Vector3 place, float metres);

        /// <summary>Metres to the nearest living zombie, infinite without one.</summary>
        float NearestTo(Vector3 place);

        /// <summary>It stands where it is, without wandering, until it notices somebody (ADR 047).</summary>
        void SetLurking(int index);

        /// <summary>
        /// Takes the living ones within <paramref name="metres"/> of a place away at once, without a death; guards stay. Not
        /// while a tick is being stepped or composed. Returns how many.
        /// </summary>
        int RemoveNear(Vector3 place, float metres, uint tick);

        /// <summary>Whether the client could have drawn this zombie, alive, at that view time.</summary>
        bool CanHit(int clientId, int entityId, ViewTime view);

        /// <summary>Whether it is dead at a tick that view blends, whoever asks.</summary>
        bool IsDeadAt(int entityId, ViewTime view);
    }

    public static class ZombieServerFactory
    {
        public const string TypeName = "Game.Zombies.Server.ZombieServer, Game.Zombies.Server";

        /// <summary>Null in client builds.</summary>
        public static IZombieServer Create()
        {
            var type = System.Type.GetType(TypeName, throwOnError: false);
            return type != null ? (IZombieServer)System.Activator.CreateInstance(type) : null;
        }
    }
}
