using System;
using System.Collections.Generic;
using System.Globalization;
using Game.Survival;

namespace Game.Net.FishNet.Survival
{
    /// <summary>
    /// Survival options of a server (ADR 023 S9), for test runs: <c>-survivalTimeScale N</c> makes food and water run out N
    /// times faster (1 to <see cref="SurvivalSettings.MaxTimeScale"/>, default 1); <c>-survivalKit N</c> gives every new
    /// life N of each item that heals, stops bleeding, feeds or quenches thirst, in the backpack with the starter kit (0 to
    /// <see cref="MaxKitEach"/>, default 0 = off), so bots have something to use. The last occurrence wins. Parsed here
    /// because <c>LaunchOptions</c> is closed (ADR 014), and it ignores flags it does not know.
    /// </summary>
    public struct SurvivalLaunchOptions
    {
        public const string TimeScaleFlag = "-survivalTimeScale";
        public const string KitFlag = "-survivalKit";
        public const int MaxKitEach = 20;

        public int TimeScale;

        /// <summary>How many of each survival item a new life gets; 0 = none.</summary>
        public int KitEach;

        public static SurvivalLaunchOptions Parse(IReadOnlyList<string> args, List<string> warnings = null)
        {
            var options = new SurvivalLaunchOptions { TimeScale = 1 };
            for (var i = 0; args != null && i < args.Count; i++)
            {
                var isScale = string.Equals(args[i], TimeScaleFlag, StringComparison.OrdinalIgnoreCase);
                if (!isScale && !string.Equals(args[i], KitFlag, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var next = i + 1 < args.Count ? args[i + 1] : string.Empty;
                var read = int.TryParse(next, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value);
                if (isScale)
                {
                    if (read && value >= 1 && value <= SurvivalSettings.MaxTimeScale)
                    {
                        options.TimeScale = value;
                    }
                    else
                    {
                        warnings?.Add($"{TimeScaleFlag} '{next}' is not a whole number from 1 to {SurvivalSettings.MaxTimeScale}; " +
                                      "food and water run out at the normal speed");
                        options.TimeScale = 1;
                    }
                }
                else if (read && value >= 0 && value <= MaxKitEach)
                {
                    options.KitEach = value;
                }
                else
                {
                    warnings?.Add($"{KitFlag} '{next}' is not a whole number from 0 to {MaxKitEach}; nobody gets a survival kit");
                    options.KitEach = 0;
                }
            }

            return options;
        }
    }
}
