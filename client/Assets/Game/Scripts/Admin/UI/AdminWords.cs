using System;
using System.Globalization;
using Game.Net;

namespace Game.Admin.UI
{
    /// <summary>What the panel says, in plain words.</summary>
    public static class AdminWords
    {
        /// <summary>How long a mute or a ban can be; the last one is the most the API takes.</summary>
        public static readonly (string Name, int Minutes)[] Times =
        {
            ("10 minutes", 10), ("1 hour", 60), ("1 day", 1440), ("7 days", 10080), ("30 days", 43200), ("10 years", 5256000),
        };

        /// <summary>The answer to a request for <paramref name="asked"/>: a refusal names the command on the machine that can do it.</summary>
        public static string Of(AdminAnswer answer, AdminAction asked) =>
            answer == AdminAnswer.TooMany && asked == AdminAction.World ? "it was changed a moment ago. Try again."
            : answer != AdminAnswer.NotThisRun ? Of(answer)
            : asked == AdminAction.Mute ? NotThisRun("mute or unmute")
            : asked == AdminAction.Ban ? NotThisRun("ban or unban")
            : Of(answer);

        private static string NotThisRun(string command) =>
            $"refused: an admin, or not here since the server started. Only the {command} command on the machine can do that.";

        public static string Of(AdminAnswer answer) => answer switch
        {
            AdminAnswer.Done => "done.",
            AdminAnswer.Gone => "the player is not in the game any more.",
            AdminAnswer.Dead => "not while one of the two is dead.",
            AdminAnswer.NoRoom => "nobody can stand there.",
            AdminAnswer.OtherAdmin => "not with another admin.",
            AdminAnswer.TooMany => "too many. Wait a few minutes.",
            AdminAnswer.NoAccounts => "this server has no accounts.",
            AdminAnswer.NoAnswer => "no answer from the account service. It may have worked all the same: look again.",
            AdminAnswer.Refused => "the account service said no.",
            AdminAnswer.NoZombies => "this server has no zombies.",
            AdminAnswer.Some => "only some of them: there is no room for more.",
            AdminAnswer.Off => "this server runs without it.",
            AdminAnswer.NotThisRun => NotThisRun("ban, unban, mute or unmute"),
            _ => "the server did not accept it.",
        };

        /// <summary>How much of a kind of weather, percent.</summary>
        public static readonly byte[] Strengths = { 100, 75, 50, 25 };

        /// <summary>How long a change of the world takes.</summary>
        public static readonly (string Name, ushort Seconds)[] Spans =
        {
            ("over 30 seconds", 30), ("over 2 minutes", 120), ("over 5 minutes", 300), ("over 5 seconds", 5),
        };

        /// <summary>The state of one player, short.</summary>
        public static string Of(in AdminPlayerInfo player)
        {
            var text = player.Has(AdminPlayerFlags.Left) ? "has left"
                : !player.Has(AdminPlayerFlags.Alive) ? "dead"
                : player.Health.ToString(CultureInfo.InvariantCulture) + " %";
            if (player.Has(AdminPlayerFlags.Muted)) text += ", muted";
            if (player.Has(AdminPlayerFlags.GodMode)) text += ", god";
            if (player.Has(AdminPlayerFlags.Odd)) text += ", look";
            if (player.Has(AdminPlayerFlags.Self)) return text + ", you";
            return player.Has(AdminPlayerFlags.Admin) ? text + ", admin" : text;
        }

        /// <summary>
        /// What the server counted about the chosen player (ADR 042), one line each. It never says what the numbers mean: a bad
        /// connection makes odd ones too, and only a person who watches can tell.
        /// </summary>
        public static string[] Of(in ShooterNumbers n, bool isOdd)
        {
            var hits = n.PlayerHits == 0 ? "none hit a player"
                : $"{Count(n.PlayerHits)} hit players ({Percent(n.Headshots, n.PlayerHits)} in the head, {n.HitMetres} m away)";
            return new[]
            {
                $"Since the server started: {Count(n.Shots)} shots, {hits}, {Count(n.Kills)} killed.",
                $"Shots refused: {Count(n.Refused)}. Not where it looked: {Count(n.WrongDirection)}. Its gun did not fire: {Count(n.NotFired)}.",
                $"Aimed too far back in time: {Count(n.LateView)}. Too much movement sent: {Count(n.Throttled / NetworkTimings.ServerTickRate)} s.",
                isOdd ? "Look at this player: something was unusual in the last 10 minutes. A bad connection can do that too." : string.Empty,
            };
        }

        private static string Count(int value) => value.ToString("N0", CultureInfo.InvariantCulture);

        private static string Percent(int part, int of) => (100L * part / of).ToString(CultureInfo.InvariantCulture) + " %";

        public static int ByName(AdminPlayerInfo a, AdminPlayerInfo b)
        {
            var left = a.Has(AdminPlayerFlags.Left).CompareTo(b.Has(AdminPlayerFlags.Left)); // who is here comes first
            return left != 0 ? left
                : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase) is var name && name != 0 ? name
                : a.Character.CompareTo(b.Character);
        }
    }
}
