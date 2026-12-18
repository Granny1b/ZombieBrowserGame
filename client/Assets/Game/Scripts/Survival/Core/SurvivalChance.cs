namespace Game.Survival
{
    /// <summary>Where the rules get their luck from, so tests can be exact (ADR 023 S2).</summary>
    public interface IChance
    {
        /// <summary>A number from 0 to 999.</summary>
        int NextPermille();
    }

    /// <summary>The server's luck: a small xorshift stream, no allocation. Seed it from something players cannot know.</summary>
    public sealed class SurvivalRandom : IChance
    {
        private ulong _state;

        public SurvivalRandom(ulong seed)
        {
            _state = seed != 0ul ? seed : 0x9E3779B97F4A7C15ul;
        }

        public int NextPermille()
        {
            // xorshift64*
            _state ^= _state >> 12;
            _state ^= _state << 25;
            _state ^= _state >> 27;
            var value = _state * 0x2545F4914F6CDD1Dul;
            return (int)((value >> 32) % 1000ul);
        }
    }
}
