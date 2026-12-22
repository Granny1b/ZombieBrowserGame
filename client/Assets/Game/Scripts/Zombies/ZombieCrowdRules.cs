using Game.Net;

namespace Game.Zombies
{
    /// <summary>Limits of the server's crowd that a test or a launch option may change (ADR 025). Not in any hash: clients need not know them.</summary>
    public struct ZombieCrowdRules
    {
        /// <summary>Zombies a client is sent at most, nearest first.</summary>
        public int MaxPerClient;

        /// <summary>New ones per client and update of its set, so walking into a horde is spread over a few messages.</summary>
        public int MaxEntersPerUpdate;

        /// <summary>
        /// An idle zombie farther than this from every player, and too far to see one, moves in longer steps, metres
        /// (<see cref="NetInterest.CrowdFastRateDistance"/>). 40 = as it was before ADR 025.
        /// </summary>
        public float FastRateM;

        public static ZombieCrowdRules Default => new ZombieCrowdRules
        {
            MaxPerClient = 40, MaxEntersPerUpdate = 8, FastRateM = NetInterest.CrowdFastRateDistance,
        };
    }
}
