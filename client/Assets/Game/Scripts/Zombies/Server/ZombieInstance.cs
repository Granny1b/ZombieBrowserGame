using UnityEngine;

namespace Game.Zombies.Server
{
    /// <summary>One body of the crowd (ADR 006 Z1). Its index is its network id; only the server has one.</summary>
    internal sealed class ZombieInstance
    {
        public bool Active;
        public int Index;
        public int DefinitionIndex;
        public ZombieSettings Settings;
        public uint Outfit;

        /// <summary>The zone of the map's layout it was made for (ADR 032), -1 = none. It stays that zone's wherever it goes.</summary>
        public int Zone = -1;

        /// <summary>A mission's guard (ADR 038): no admin takes it away.</summary>
        public bool Guard;

        /// <summary>It stands still until it notices somebody for the first time (ADR 047).</summary>
        public bool Lurks;

        /// <summary>Which life of all this server process gave: from 1 on, never the same again.</summary>
        public uint Generation;
        public LimbLoss Loss;
        public readonly int[] Health = new int[ZombieAnatomy.Count];
        public ZombieState State;

        /// <summary>Shots the helmet still stops; 0 = the head is bare.</summary>
        public int Helmet;
        public bool HelmetLost => Settings.HelmetHits > 0 && Helmet <= 0;

        /// <summary>The way it is on: the line between two keyframes is its true position.</summary>
        public ZombieKey From;
        public ZombieKey To;

        /// <summary>Set in the tick that gave it a new keyframe.</summary>
        public bool Moved;
        public Vector3Int Step;
        public bool KeepsYaw;

        /// <summary>Facing with more precision than the wire has, degrees.</summary>
        public float Yaw;
        public Vector3 Home;
        public uint Random;

        public int Target = -1;
        public Vector3 TargetFeet;
        public uint TargetSeen;

        /// <summary>When it forgets a target it does not see.</summary>
        public uint GiveUpAt;

        /// <summary>Another player than its target who hit it since it last decided, -1 = nobody.</summary>
        public int HitBy = -1;

        /// <summary>A hit turned it to this player: until then only somebody clearly nearer takes it off them again.</summary>
        public int HoldFor = -1;
        public uint HoldUntil;

        /// <summary>How many of the nearer players it has looked for in vain since it last began with the nearest.</summary>
        public int Hidden;

        // A sound it will react to: who made it, where, and when it turns its head.
        public bool Heard;
        public int HeardFrom;
        public Vector3 HeardAt;
        public uint HeardTick;

        /// <summary>The way around the walls it is on: the corners left to walk to.</summary>
        public readonly Vector3[] Corners = new Vector3[12];
        public int CornerCount;
        public int Corner;
        public Vector3 PathGoal;
        public uint PathTick;

        /// <summary>When it may ask for a way again, and whether the last one was too long to keep whole.</summary>
        public uint NextPath;
        public bool PathCut;

        // Whether it can walk straight to a place, as last looked up (ZombieBrain.Straight).
        public bool StraightKnown;
        public bool StraightFree;
        public Vector3 StraightGoal;
        public uint StraightTick;

        public bool HasGoal;
        public Vector3 Goal;
        public int Stuck;
        public uint PauseUntil;

        public uint BusyUntil;
        public bool Attacking;
        public uint AttackImpact;
        public int AttackTarget;
        public uint NextAttack;
        public byte AttackCount;

        public uint DeathTick;

        /// <summary>
        /// Nobody is anywhere near and it has nothing to do: it stands still, costs nothing and is not in the hitbox history
        /// (ADR 025). It still hears shots and can be hit; both wake it.
        /// </summary>
        public bool Asleep;

        /// <summary>It stays awake until then at least.</summary>
        public uint AwakeUntil;

        /// <summary>When the index may be used again (no shot can be rewound to its last life any more).</summary>
        public uint ReusableAt;

        public bool Alive => Active && State != ZombieState.Dead;

        public uint NextRandom()
        {
            var x = Random == 0u ? 0x9E3779B9u : Random;
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
            return Random = x;
        }

        /// <summary>0 (inclusive) to 1 (exclusive).</summary>
        public float Next01() => (NextRandom() >> 8) * (1f / 16777216f);
    }
}
