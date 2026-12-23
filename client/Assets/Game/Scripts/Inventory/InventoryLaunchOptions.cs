using System;
using System.Collections.Generic;
using System.Globalization;

namespace Game.Inventory
{
    /// <summary>
    /// Inventory options of a server process (ADR 007): <c>-lootRefill S</c> (dev: loot spots refill S seconds after they
    /// were emptied, whoever is near; 0 = the normal rule, the default), <c>-loot off</c> (no loot spots) and
    /// <c>-itemAudit</c> (dev: count every item in the match each few seconds and log what does not balance), <c>-partsKit</c>
    /// (tests only: every new life starts with a silencer, a red dot sight and a large magazine in the backpack). Like
    /// <c>LaunchOptions</c> the last occurrence wins.
    /// </summary>
    public struct InventoryLaunchOptions
    {
        /// <summary>0 = <see cref="NormalRefillS"/> and only with nobody near.</summary>
        public float TestRefillS;

        public bool NoLoot;

        /// <summary>TEST ONLY: parts for weapons in every starting kit (ADR 034).</summary>
        public bool PartsKit;

        public bool Audit;

        /// <summary>A bot leaves items alone (<c>-botLoot off</c>), as before ADR 007.</summary>
        public bool BotsIgnoreLoot;

        /// <summary>ADR 007 Q5.</summary>
        public const float NormalRefillS = 15f * 60f;

        public static InventoryLaunchOptions Parse(IReadOnlyList<string> args, List<string> warnings = null)
        {
            var options = default(InventoryLaunchOptions);
            for (var i = 0; i < args.Count; i++)
            {
                var next = i + 1 < args.Count ? args[i + 1] : null;
                if (Is(args[i], "-itemAudit"))
                {
                    options.Audit = true;
                }
                else if (Is(args[i], "-partsKit"))
                {
                    options.PartsKit = true;
                }
                else if (Is(args[i], "-botLoot"))
                {
                    options.BotsIgnoreLoot = Is(next, "off");
                }
                else if (Is(args[i], "-loot"))
                {
                    options.NoLoot = Is(next, "off");
                }
                else if (Is(args[i], "-lootRefill"))
                {
                    if (float.TryParse(next, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && seconds >= 0f &&
                        seconds <= 86400f)
                    {
                        options.TestRefillS = seconds;
                    }
                    else
                    {
                        warnings?.Add($"-lootRefill '{next}' is not a number of seconds; the normal rule is used");
                    }
                }
            }

            return options;
        }

        private static bool Is(string arg, string flag) => string.Equals(arg, flag, StringComparison.OrdinalIgnoreCase);
    }
}
