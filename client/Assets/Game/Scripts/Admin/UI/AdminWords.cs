using System;
using System.Globalization;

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
        public static string Of(AdminAnswer answer, AdminAction asked) => answer != AdminAnswer.NotThisRun ? Of(answer)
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
            AdminAnswer.NotThisRun => NotThisRun("ban, unban, mute or unmute"),
            _ => "the server did not accept it.",
        };

        /// <summary>The state of one player, short.</summary>
        public static string Of(in AdminPlayerInfo player)
        {
            var text = player.Has(AdminPlayerFlags.Left) ? "has left"
                : !player.Has(AdminPlayerFlags.Alive) ? "dead"
                : player.Health.ToString(CultureInfo.InvariantCulture) + " %";
            if (player.Has(AdminPlayerFlags.Muted)) text += ", muted";
            if (player.Has(AdminPlayerFlags.GodMode)) text += ", god";
            if (player.Has(AdminPlayerFlags.Self)) return text + ", you";
            return player.Has(AdminPlayerFlags.Admin) ? text + ", admin" : text;
        }

        public static int ByName(AdminPlayerInfo a, AdminPlayerInfo b)
        {
            var left = a.Has(AdminPlayerFlags.Left).CompareTo(b.Has(AdminPlayerFlags.Left)); // who is here comes first
            return left != 0 ? left
                : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase) is var name && name != 0 ? name
                : a.Character.CompareTo(b.Character);
        }
    }
}
