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
        public LimbLoss Loss;
        public readonly int[] Health = new int[ZombieAnatomy.Count];
        public ZombieState State;

        /// <summary>The way it is on: the line between two keyframes is its true position.</summary>
        public ZombieKey From;
        public ZombieKey To;

        /// <summary>Set in the tick that gave it a new keyframe.</summary>
        public bool Moved;
        public Vector3Int Step;

        /// <summary>Facing with more precision than the wire has, degrees.</summary>
        public float Yaw;
        public Vector3 Home;
        public uint Random;

        public int Target = -1;
        public Vector3 TargetFeet;
        public uint TargetSeen;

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
