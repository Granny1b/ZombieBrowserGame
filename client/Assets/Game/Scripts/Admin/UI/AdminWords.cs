using System;
using System.Collections.Generic;
using System.Globalization;
using Game.Inventory;
using Game.Net;
using Game.Weapons;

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
            : answer == AdminAnswer.Nothing && asked == AdminAction.RemoveZombies ? "there are no zombies near you."
            : answer == AdminAnswer.Nothing && asked == AdminAction.StopRestart ? "there is no countdown."
            : answer == AdminAnswer.Dead && asked == AdminAction.Bag ? "the player is dead: the things are on the body."
            : answer == AdminAnswer.NotThisRun && asked == AdminAction.EndBan
                ? "refused: this account is an admin now. Only the unban or unmute command on the machine can do that."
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
            AdminAnswer.Nothing => "there was nothing to do.",
            AdminAnswer.NotLatest => "this server is set to a fixed version of the weapon numbers, so it would never play new ones. The owner has to set it to \"latest\" on the machine.",
            AdminAnswer.Outdated => "the server does not play the newest weapon numbers. Start it again first, then change them.",
            AdminAnswer.BadNumbers => "these numbers do not work.",
            AdminAnswer.Busy => "another admin is changing the weapons right now.",
            AdminAnswer.RestartPlanned => "a countdown to a restart runs already.",
            AdminAnswer.NoRestart => "nothing would start this server again: it is not one that saves.",
            AdminAnswer.Ending => "the server is ending already.",
            AdminAnswer.NotSaving => "not now: the account service does not answer, and what is not saved yet would be lost.",
            AdminAnswer.TooSoon => "the server started only a moment ago. Wait a minute.",
            AdminAnswer.Later => "the new numbers are saved, but the server cannot start again now. It plays them after its next start.",
            AdminAnswer.OldApi => "the account service is too old for this. It needs an update.",
            _ => "the server did not accept it.",
        };

        /// <summary>How much of a kind of weather, percent.</summary>
        public static readonly byte[] Strengths = { 100, 75, 50, 25 };

        /// <summary>How long a change of the world takes.</summary>
        public static readonly (string Name, ushort Seconds)[] Spans =
        {
            ("over 30 seconds", 30), ("over 2 minutes", 120), ("over 5 minutes", 300), ("over 5 seconds", 5),
        };

        /// <summary>What a restart does to everybody: the question before every one says it.</summary>
        public const string RestartMeans =
            "Everybody is sent out and comes back by themselves in about half a minute. Loot on the ground and bodies are lost.";

        /// <summary>The countdown, for everybody.</summary>
        public static string Restart(int seconds, bool isForWeapons) =>
            (seconds > 0 ? $"The server starts again in {seconds.ToString(CultureInfo.InvariantCulture)} s" : "The server starts again now") +
            (isForWeapons ? " with new weapon numbers" : string.Empty) + ". You come back by yourself. What lies on the ground will be gone.";

        /// <summary>A line for everybody that is no countdown.</summary>
        public static string Of(in ServerNews news) => news.Kind switch
        {
            ServerNewsKind.Message => "Message from an admin: " + news.Text,
            ServerNewsKind.RestartStopped => "The server does not start again now: the countdown was stopped.",
            _ => string.Empty,
        };

        /// <summary>Unix seconds as the clock of this computer shows them.</summary>
        public static string Time(long unix) => unix <= 0 || unix > 253402300799 // the last second a date can have
            ? "not known"
            : DateTimeOffset.FromUnixTimeSeconds(unix).ToLocalTime().ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture);

        /// <summary>The second line of a ban or mute; the first one has the names.</summary>
        public static string About(in AdminBan ban) =>
            $"{(ban.IsMute ? "No chat" : "Banned")} until {Time(ban.Until)}" + (ban.GivenAt > 0 ? $", since {Time(ban.GivenAt)}" : string.Empty) +
            (string.IsNullOrEmpty(ban.Reason) ? ". No reason was given." : ". Reason: " + ban.Reason);

        public static string NameOf(in AdminBan ban) => string.IsNullOrEmpty(ban.Names) ? "(an account without a character)" : ban.Names;

        private static readonly string[] Worn = { "Weapon 1", "Weapon 2", "Weapon 3", "Weapon 4", "Vest", "Helmet", "Backpack" };

        /// <summary>Where it is: the keys of the weapons, as the inventory shows them.</summary>
        public static string PlaceOf(in CarriedItem item) =>
            item.Place != InventoryPlace.Equipment ? "In the pack"
            : item.Slot >= 0 && item.Slot < Worn.Length ? Worn[item.Slot] : "Worn";

        /// <summary>The state of one carried thing: rounds, condition, and its parts by name. Empty = there is nothing to say.</summary>
        public static string About(in CarriedItem item, ItemContent content)
        {
            var words = new List<string>();
            var settings = content.Catalog.IsItem(item.Item) ? content.Catalog[item.Item] : null;
            if (settings != null && settings.MagazineSize > 0)
            {
                words.Add($"{item.Rounds.ToString(CultureInfo.InvariantCulture)} rounds in it");
            }

            if (settings != null && settings.MaxDurability > 0)
            {
                words.Add($"{Percent(item.Condition, settings.MaxDurability)} condition");
            }

            for (var place = 0; place < WeaponParts.Places; place++)
            {
                if (item.Parts[place] > 0)
                {
                    words.Add(content.PartOf(item.Parts[place]) is { } part && !string.IsNullOrEmpty(part.DisplayName) ? part.DisplayName : "an unknown part");
                }
            }

            return string.Join(", ", words);
        }

        /// <summary>One change of a weapon number, for the question before it is published.</summary>
        public static string Of(in WeaponChange change, WeaponCatalog running)
        {
            var (weapon, number) = (running.Weapons[change.Weapon], WeaponTuning.Find(change.Number));
            return $"{WeaponWords.Name(weapon)}, {number.NameOn(weapon)}: from {number.Bare(number.Get(weapon))} to {number.Show(change.Value)}";
        }

        /// <summary>"1 change", "2 changes".</summary>
        public static string Count(int count, string one) => count.ToString(CultureInfo.InvariantCulture) + " " + one + (count == 1 ? string.Empty : "s");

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
