using System.Diagnostics;
using System.Text;
using Game.Net;

namespace Game.Zombies
{
    /// <summary>The parts of the crowd's tick that are timed. <see cref="Sight"/> to <see cref="Push"/> are parts of <see cref="Decide"/>.</summary>
    public enum ZombiePhase
    {
        /// <summary>The whole crowd tick.</summary>
        Tick = 0,

        /// <summary>Reading the players and adding zombies.</summary>
        Spawn,
        Damage,
        Senses,
        Decide,
        Record,

        /// <summary>Who is sent what, all clients.</summary>
        Compose,

        /// <summary>Writing the messages into the network library, all clients.</summary>
        Send,
        Sight,
        Paths,
        Move,
        Push,
    }

    /// <summary>Milliseconds per tick and phase since the last stats line. Never allocates after it was made.</summary>
    public sealed class ZombieTimings
    {
        /// <summary>The parts of a decision are timed in one of this many ticks: reading the clock costs too, 8 times per zombie.</summary>
        public const uint DetailTicks = 5;

        private const int Phases = (int)ZombiePhase.Push + 1;
        private static readonly string[] Names =
            { "tick", "spawn", "damage", "senses", "decide", "record", "compose", "send", "sight", "paths", "move", "push" };

        private readonly RecentTimes[] _times = new RecentTimes[Phases];
        private readonly long[] _parts = new long[Phases];

        public ZombieTimings()
        {
            for (var i = 0; i < Phases; i++) _times[i] = new RecentTimes();
        }

        /// <summary>This tick times the parts of a decision.</summary>
        public bool Detail { get; private set; }

        public RecentTimes this[ZombiePhase phase] => _times[(int)phase];

        public static long Now => Stopwatch.GetTimestamp();

        public void BeginTick(uint tick)
        {
            Detail = tick % DetailTicks == 0u;
            System.Array.Clear(_parts, 0, Phases);
        }

        /// <summary>Adds the time since <paramref name="start"/> to a phase of this tick and returns the time now.</summary>
        public long Add(ZombiePhase phase, long start)
        {
            var now = Stopwatch.GetTimestamp();
            _parts[(int)phase] += now - start;
            return now;
        }

        public void EndTick()
        {
            for (var i = 0; i < Phases; i++)
            {
                if (i < (int)ZombiePhase.Sight || Detail)
                {
                    _times[i].Add(_parts[i] * 1000d / Stopwatch.Frequency);
                }
            }
        }

        public void Clear()
        {
            foreach (var times in _times) times.Clear();
        }

        public void TakeJson(StringBuilder json)
        {
            json.Append('{');
            for (var i = 0; i < Phases; i++)
            {
                json.Append(i > 0 ? ",\"" : "\"").Append(Names[i]).Append("\":");
                _times[i].TakeJson(json);
            }

            json.Append('}');
        }
    }
}
