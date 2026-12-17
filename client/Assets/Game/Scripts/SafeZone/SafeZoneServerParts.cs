using System;
using System.Collections.Generic;
using System.Globalization;
using Game.Net.Combat;
using UnityEngine;

namespace Game.SafeZone
{
    /// <summary>Where a player stands on the server now. False when it has no living object.</summary>
    public delegate bool FindPlayerPlace(int entityId, out Vector3 feet);

    /// <summary>The rule that nobody is hurt in a safe zone; only server builds and the editor have it.</summary>
    public static class SafeZoneRuleFactory
    {
        public const string TypeName = "Game.SafeZone.Server.SafeZoneRule, Game.SafeZone.Server";

        /// <param name="now">Seconds, never backwards.</param>
        /// <param name="hurtSeconds">So long after hurting another player nobody is protected; 0 = everybody always is.</param>
        /// <returns>Null in client builds.</returns>
        public static IDamageRule Create(FindPlayerPlace find, Func<double> now, float hurtSeconds)
        {
            var type = Type.GetType(TypeName, throwOnError: false);
            return type != null ? (IDamageRule)Activator.CreateInstance(type, find, now, hurtSeconds) : null;
        }
    }

    /// <summary>
    /// Server: <c>-safeZoneHurt S</c> = who hurt another player in the last S seconds is not protected in a safe zone (ADR 020
    /// Q3b). 0, the default, is off. The last occurrence wins. Bot: <c>-botStash S</c> (a test of the
    /// stash: it plays with it for S seconds, then shows what it has; 0 = for ever).
    /// </summary>
    public struct SafeZoneLaunchOptions
    {
        public float HurtSeconds;

        public bool BotUsesStash;
        public float BotStashSeconds;

        public static SafeZoneLaunchOptions Parse(IReadOnlyList<string> args, List<string> warnings = null)
        {
            var options = new SafeZoneLaunchOptions();
            for (var i = 0; i < args.Count; i++)
            {
                if (string.Equals(args[i], "-botStash", StringComparison.OrdinalIgnoreCase))
                {
                    options.BotUsesStash = true;
                    float.TryParse(i + 1 < args.Count ? args[i + 1] : "0", NumberStyles.Float, CultureInfo.InvariantCulture, out options.BotStashSeconds);
                }

                if (!string.Equals(args[i], "-safeZoneHurt", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var next = i + 1 < args.Count ? args[i + 1] : string.Empty;
                if (float.TryParse(next, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && seconds >= 0f && seconds <= 600f)
                {
                    options.HurtSeconds = seconds;
                }
                else
                {
                    warnings?.Add($"-safeZoneHurt '{next}' is not a number of seconds up to 600; it is ignored");
                }
            }

            return options;
        }
    }
}
