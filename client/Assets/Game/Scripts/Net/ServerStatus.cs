using System;
using System.IO;
using System.Globalization;
using Game.Contracts.Api;
using Game.Contracts.GameServer;
using UnityEngine;
using UnityEngine.Profiling;

namespace Game.Net
{
    /// <summary>What a server measured since it was last reported. The stats line and the status have one each, filled together.</summary>
    public sealed class StatsWindow
    {
        private TrafficTotals _totals;
        private float _start;

        /// <summary>Work per tick, in milliseconds.</summary>
        public DurationSamples TickMs { get; } = new DurationSamples();

        /// <summary>Ticks that were run.</summary>
        public int Ticks { get; set; }

        public float Seconds(float now) => now - _start;

        /// <summary>The traffic of all clients per second.</summary>
        public NetTrafficRates Traffic(in TrafficTotals totals, float now) => TrafficTotals.Rate(_totals, totals, Seconds(now));

        public void Restart(float now, in TrafficTotals totals)
        {
            _start = now;
            _totals = totals;
            Ticks = 0;
            TickMs.Clear();
        }
    }

    /// <summary>
    /// Server: tells the API every 15 seconds how it is doing (ADR 036), over <see cref="IRunApi"/> and never over the save
    /// journal. One that is lost does no harm and is never repeated.
    /// </summary>
    public sealed class ServerStatus
    {
        public const float EverySeconds = 15f;

        private bool _asking;
        private bool _warned;
        private int _start; // answers to an earlier start of the server count for nothing

        public StatsWindow Window { get; } = new StatsWindow();

        public void Restart(float now, in TrafficTotals totals)
        {
            Window.Restart(now, totals);
            _asking = false;
            _start++;
        }

        /// <summary>Every frame; does something only when the 15 seconds are over.</summary>
        /// <param name="api">Null on a server that saves nothing: then nobody is told.</param>
        /// <param name="count">Asked only when a status is sent.</param>
        public void Tick(float now, in TrafficTotals totals, IRunApi api, Func<Counts> count)
        {
            var seconds = Window.Seconds(now);
            if (seconds < EverySeconds)
            {
                return;
            }

            if (api != null && !_asking) // one at a time: an API that hangs gets no queue of them
            {
                var tick = Window.TickMs.Summarize();
                var net = Window.Traffic(totals, now);
                var counts = count();
                var status = new ServerStatusRequest
                {
                    players = counts.Players,
                    places = counts.Places,
                    zombies = counts.Zombies,
                    seconds = seconds,
                    ticksPerSecond = Window.Ticks / seconds,
                    tickP50Ms = tick.P50,
                    tickP99Ms = tick.P99,
                    tickMaxMs = tick.Max,
                    kilobytesInPerSecond = net.BytesInPerSecond / 1024f,
                    kilobytesOutPerSecond = net.BytesOutPerSecond / 1024f,
                    memoryMb = MemoryMb(),
                    journalWaiting = Math.Max(0, counts.SavesWaiting),
                };
                _asking = true;
                var start = _start;
                api.Post<ServerStatusRequest>(ApiRoutes.GameServerStatus, status, (code, _, error) => OnAnswer(start, code, error));
            }

            Window.Restart(now, totals);
        }

        public struct Counts
        {
            public int Players;
            public int Places;
            public int Zombies;
            public int SavesWaiting;
        }

        private void OnAnswer(int start, int status, string code)
        {
            if (start != _start)
            {
                return;
            }

            _asking = false;
            if (status != 0 && (status < 200 || status >= 300) && !_warned)
            {
                _warned = true; // once: an older API answers like this for ever
                Debug.LogWarning($"[Stats] the API does not take this server's status: {status} {code}");
            }
        }

        /// <summary>What the process really holds in memory; without Linux what Unity reserved.</summary>
        private static int MemoryMb()
        {
            const int mb = 1024 * 1024;
            try
            {
                if (File.Exists("/proc/self/statm"))
                {
                    var pages = File.ReadAllText("/proc/self/statm").Split(' ')[1];
                    return (int)(long.Parse(pages, CultureInfo.InvariantCulture) * Environment.SystemPageSize / mb);
                }
            }
            catch (Exception)
            {
                // The number is only for a curve.
            }

            return (int)(Profiler.GetTotalReservedMemoryLong() / mb);
        }
    }
}
