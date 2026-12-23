using System;
using System.Collections.Generic;
using System.Globalization;

namespace Game.Net
{
    /// <summary>
    /// How the server protects itself (ADR 036). 0 switches a limit off; the last occurrence of an option wins.
    /// <code>
    /// -maxPlayers 24       players at the same time (env GAMESERVER_MAX_PLAYERS)
    /// -guardMessages 300   messages a second from one client
    /// -guardKilobytes 64   kilobytes a second from one client
    /// -guardSeconds 3      so many bad seconds in a row before a client goes (or its average over 20 s is above a limit)
    /// -guardPerAddress 10  connections from one public address
    /// </code>
    /// </summary>
    public struct GuardOptions
    {
        public const string MaxPlayersVariable = "GAMESERVER_MAX_PLAYERS";

        public int MaxPlayers;
        public int MessagesPerSecond;
        public int KilobytesPerSecond;
        public int FloodSeconds;
        public int PerAddress;

        /// <summary>An honest client sends about 40 messages and 3 KB a second (ADR 036).</summary>
        public static GuardOptions Default => new GuardOptions
        {
            MaxPlayers = 24, MessagesPerSecond = 300, KilobytesPerSecond = 64, FloodSeconds = 3, PerAddress = 10,
        };

        public static GuardOptions Parse(IReadOnlyList<string> args, Func<string, string> env = null, List<string> warnings = null)
        {
            var o = Default;
            Read(MaxPlayersVariable, env?.Invoke(MaxPlayersVariable), 0, 1000, ref o.MaxPlayers, warnings);
            for (var i = 0; i < args.Count; i++)
            {
                var next = i + 1 < args.Count ? args[i + 1] : string.Empty;
                switch (args[i]?.ToLowerInvariant())
                {
                    case "-maxplayers": Read(args[i], next, 0, 1000, ref o.MaxPlayers, warnings); break;
                    case "-guardmessages": Read(args[i], next, 0, 1000000, ref o.MessagesPerSecond, warnings); break;
                    case "-guardkilobytes": Read(args[i], next, 0, 1000000, ref o.KilobytesPerSecond, warnings); break;
                    case "-guardseconds": Read(args[i], next, 1, 60, ref o.FloodSeconds, warnings); break;
                    case "-guardperaddress": Read(args[i], next, 0, 1000, ref o.PerAddress, warnings); break;
                }
            }

            return o;
        }

        public override string ToString() =>
            $"players {Limit(MaxPlayers)}, messages/s {Limit(MessagesPerSecond)}, KB/s {Limit(KilobytesPerSecond)} for {FloodSeconds} s, " +
            $"connections per address {Limit(PerAddress)}";

        private static string Limit(int value) => value > 0 ? value.ToString(CultureInfo.InvariantCulture) : "off";

        // A value that cannot be read keeps what was there: a typing error must not switch a protection off.
        private static void Read(string name, string text, int min, int max, ref int value, List<string> warnings)
        {
            if (string.IsNullOrWhiteSpace(text) && name == MaxPlayersVariable)
            {
                return;
            }

            if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var read) && read >= min && read <= max)
            {
                value = read;
            }
            else
            {
                warnings?.Add($"{name} '{text}' is not a whole number from {min} to {max}; using {value}");
            }
        }
    }
}
