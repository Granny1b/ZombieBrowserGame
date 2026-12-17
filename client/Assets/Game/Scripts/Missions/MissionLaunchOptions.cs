using System;
using System.Collections.Generic;
using System.Globalization;

namespace Game.Missions
{
    /// <summary>
    /// Mission options of a process (ADR 013). Server: <c>-missions off</c>, and <c>-missionWait S</c> (dev: a mission can be
    /// done again after S seconds). Bot: <c>-botMission T03</c> (the bot does the mission with such a station). The last
    /// occurrence wins.
    /// </summary>
    public struct MissionLaunchOptions
    {
        public bool Off;

        /// <summary>Negative = every mission's own waiting time.</summary>
        public float WaitSeconds;

        /// <summary>The start of a station id; empty = an ordinary bot.</summary>
        public string BotMission;

        public static MissionLaunchOptions Parse(IReadOnlyList<string> args, List<string> warnings = null)
        {
            var options = new MissionLaunchOptions { WaitSeconds = -1f, BotMission = string.Empty };
            for (var i = 0; i < args.Count; i++)
            {
                var next = i + 1 < args.Count ? args[i + 1] : string.Empty;
                if (Is(args[i], "-missions"))
                {
                    options.Off = Is(next, "off");
                }
                else if (Is(args[i], "-botMission"))
                {
                    options.BotMission = next;
                }
                else if (Is(args[i], "-missionWait"))
                {
                    if (float.TryParse(next, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && seconds >= 0f && seconds <= 86400f)
                    {
                        options.WaitSeconds = seconds;
                    }
                    else
                    {
                        warnings?.Add($"-missionWait '{next}' is not a number of seconds; the normal rule is used");
                    }
                }
            }

            return options;
        }

        private static bool Is(string arg, string flag) => string.Equals(arg, flag, StringComparison.OrdinalIgnoreCase);
    }
}
