using System;
using System.Collections.Generic;
using System.Globalization;
using Game.Net;

namespace Game.Zombies
{
    /// <summary>
    /// The server's zombie test crowd (ADR 006): <c>-zombies N</c> (env <c>GAMESERVER_ZOMBIES</c>; 0 = none, the default),
    /// <c>-zombieArea M</c> (they spawn within +-M metres of the map centre, default 40) and <c>-zombieRefill N</c>
    /// (dead ones are replaced at up to N per second for the whole server, default 6; 0 = never). <c>-zombieRespawn S</c>, the older
    /// way to say it, is one every S seconds and counts only without <c>-zombieRefill</c>. <c>-zombieFastRate M</c>: idle ones
    /// farther than M metres from every player move in longer steps (<see cref="ZombieCrowdRules.FastRateM"/>), and with
    /// <c>-zombieRareRate M</c> in the longest ones (<see cref="ZombieCrowdRules.RareRateM"/>). Like <c>LaunchOptions</c> the last occurrence wins,
    /// so <c>GAMESERVER_ARGS</c> can override. <c>-zombiesPerClient N</c> (default 60) and <c>-zombieEntersPerUpdate N</c> (default 12)
    /// set how many of them a player is sent (<see cref="ZombieCrowdRules"/>, ADR 025). <c>-zombieType ID</c> makes every one of them that type, for tests.
    /// <c>-zombieZones 0</c> ignores the map's painted zones (<see cref="ZombieZoneLayout"/>, ADR 032) and spreads the zombies as before
    /// them; <c>-zombieZoneStats S</c>: how often the stats line lists the zones (default 60 s).
    /// </summary>
    public struct ZombieLaunchOptions
    {
        public const int MaxZombies = 1000;

        /// <summary>The most a client's views are made for (ADR 025, ADR 026).</summary>
        public const int MaxPerClient = 80;

        public const float DefaultRefillPerS = 6f;

        public int Count;
        public float AreaM;

        /// <summary>Zombies per second that take the place of dead ones; 0 = never.</summary>
        public float RefillPerS;

        /// <summary>The only type to spawn; null = all of them.</summary>
        public string Type;

        public ZombieCrowdRules Rules;

        /// <summary>False = the map's painted zones are not used.</summary>
        public bool UseZones;

        /// <summary>Seconds between two lists of the zones in the stats line, which would otherwise be half again as long.</summary>
        public float ZoneStatsS;

        public static ZombieLaunchOptions Parse(IReadOnlyList<string> args, Func<string, string> env, List<string> warnings = null)
        {
            var rules = ZombieCrowdRules.Default;
            rules.MaxPerClient = (int)Read(args, "-zombiesPerClient", null, rules.MaxPerClient, 1f, MaxPerClient, warnings);
            rules.MaxEntersPerUpdate = (int)Read(args, "-zombieEntersPerUpdate", null, rules.MaxEntersPerUpdate, 1f, MaxPerClient, warnings);
            rules.FastRateM = Read(args, "-zombieFastRate", null, rules.FastRateM, 0f, NetInterest.CrowdGridCellSize, warnings);
            rules.RareRateM = Read(args, "-zombieRareRate", null, rules.RareRateM, NetInterest.CrowdGridCellSize, 10000f, warnings);
            var every = Read(args, "-zombieRespawn", null, 0f, 0f, 3600f, warnings);
            var refill = Text(args, "-zombieRespawn") == null ? DefaultRefillPerS : every > 0f ? Math.Min(1f / every, ZombieRefill.MaxPerSecond) : 0f;
            return new ZombieLaunchOptions
            {
                Rules = rules,
                Count = (int)Read(args, "-zombies", env?.Invoke("GAMESERVER_ZOMBIES"), 0f, 0f, MaxZombies, warnings),
                AreaM = Read(args, "-zombieArea", null, 40f, 1f, 190f, warnings),
                RefillPerS = Read(args, "-zombieRefill", null, refill, 0f, ZombieRefill.MaxPerSecond, warnings),
                Type = Text(args, "-zombieType"),
                UseZones = Read(args, "-zombieZones", null, 1f, 0f, 1f, warnings) >= 0.5f,
                ZoneStatsS = Read(args, "-zombieZoneStats", null, 60f, 0f, 3600f, warnings),
            };
        }

        private static string Text(IReadOnlyList<string> args, string flag)
        {
            for (var i = args.Count - 2; i >= 0; i--)
            {
                if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
            }

            return null;
        }

        private static float Read(IReadOnlyList<string> args, string flag, string fallbackText, float fallback, float min, float max,
            List<string> warnings)
        {
            var text = Text(args, flag) ?? fallbackText;
            if (string.IsNullOrWhiteSpace(text))
            {
                return fallback;
            }

            if (float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value >= min && value <= max)
            {
                return value;
            }

            warnings?.Add($"{flag} '{text}' is not a number from {min} to {max}; using {fallback.ToString(CultureInfo.InvariantCulture)}");
            return fallback;
        }
    }
}
