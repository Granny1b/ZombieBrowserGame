using Game.Net;

namespace Game.Zombies
{
    /// <summary>
    /// Server: when the next zombie takes the place of a dead one (ADR 025). An even rate, never more than one per tick, so a
    /// long fight neither empties the map nor makes one tick expensive.
    /// </summary>
    public struct ZombieRefill
    {
        /// <summary>One per tick.</summary>
        public const float MaxPerSecond = NetworkTimings.ServerTickRate;

        private float _credit;

        /// <summary>Once per tick: whether to add one now. A try that finds no place is used up like any other.</summary>
        public bool Due(int alive, int target, float perSecond)
        {
            if (alive >= target || perSecond <= 0f)
            {
                _credit = 0f; // no store of missed turns: the next gap is filled at the same rate
                return false;
            }

            _credit += perSecond;
            if (_credit < NetworkTimings.ServerTickRate)
            {
                return false;
            }

            _credit -= NetworkTimings.ServerTickRate;
            return true;
        }
    }
}
