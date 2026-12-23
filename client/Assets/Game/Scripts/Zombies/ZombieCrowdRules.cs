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
        /// (<see cref="NetInterest.CrowdFastRateDistance"/>). 40, the
        /// default, is as it was; less saved nothing that could be measured, and such a one answers a hit 0.1 s later (ADR 025).
        /// </summary>
        public float FastRateM;

        /// <summary>
        /// An idle zombie farther than this from every player walks straight on in the longest steps, metres. A hit is felt at once
        /// but it turns or runs only at the end of its step, up to 0.4 s later: so not where somebody shoots through a scope.
        /// </summary>
        public float RareRateM;

        public static ZombieCrowdRules Default => new ZombieCrowdRules
        {
            MaxPerClient = 60, MaxEntersPerUpdate = 12, FastRateM = NetInterest.CrowdFastRateDistance,
            RareRateM = NetInterest.CrowdRareRateDistance,
        };
    }
}
