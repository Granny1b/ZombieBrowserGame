using System;
using System.Collections.Generic;
using System.Globalization;

namespace Game.Zombies
{
    /// <summary>
    /// The server's zombie test crowd (ADR 006): <c>-zombies N</c> (env <c>GAMESERVER_ZOMBIES</c>; 0 = none, the default),
    /// <c>-zombieArea M</c> (they spawn within +-M metres of the map centre, default 40) and <c>-zombieRespawn S</c> (a dead
    /// one is replaced at most every S seconds, default 2; 0 = never). Like <c>LaunchOptions</c> the last occurrence wins,
    /// so <c>GAMESERVER_ARGS</c> can override. <c>-zombiesPerClient N</c> (default 40) and <c>-zombieEntersPerUpdate N</c> (default 8)
    /// set how many of them a player is sent (<see cref="ZombieCrowdRules"/>, ADR 025). <c>-zombieType ID</c> makes every one of them that type, for tests. The spawn editor of Phase 6 replaces this.
    /// </summary>
    public struct ZombieLaunchOptions
    {
        public const int MaxZombies = 500;

        /// <summary>The most a client's views are made for (ADR 025, ADR 026).</summary>
        public const int MaxPerClient = 80;

        public int Count;
        public float AreaM;
        public float RespawnS;

        /// <summary>The only type to spawn; null = all of them.</summary>
        public string Type;

        public ZombieCrowdRules Rules;

        public static ZombieLaunchOptions Parse(IReadOnlyList<string> args, Func<string, string> env, List<string> warnings = null)
        {
            var rules = ZombieCrowdRules.Default;
            rules.MaxPerClient = (int)Read(args, "-zombiesPerClient", null, rules.MaxPerClient, 1f, MaxPerClient, warnings);
            rules.MaxEntersPerUpdate = (int)Read(args, "-zombieEntersPerUpdate", null, rules.MaxEntersPerUpdate, 1f, MaxPerClient, warnings);
            return new ZombieLaunchOptions
            {
                Rules = rules,
                Count = (int)Read(args, "-zombies", env?.Invoke("GAMESERVER_ZOMBIES"), 0f, 0f, MaxZombies, warnings),
                AreaM = Read(args, "-zombieArea", null, 40f, 1f, 190f, warnings),
                RespawnS = Read(args, "-zombieRespawn", null, 2f, 0f, 3600f, warnings),
                Type = Text(args, "-zombieType"),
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
