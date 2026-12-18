using System;
using System.Collections.Generic;
using System.Globalization;
using Game.Contracts.Common;
using Game.Contracts.Social;
using Game.UI;

namespace Game.Social.UI
{
    /// <summary>What the friends, the lobby and the party list say, in plain words.</summary>
    public static class SocialWords
    {
        public const string OtherAccount = "You are logged in as somebody else in another window, or not at all any more.";
        public const string NoParty = "Invite a friend, and you have a party.\nYou start together, do missions together, and cannot hurt each other.";
        public const string Called = "Your party starts...";
        public const string Playing = "Your party is playing.";
        public const string NeedsCharacter = "Make a character first.";

        /// <summary>Why a click did not work. <paramref name="notAllowed"/>: what "not allowed" means for that button.</summary>
        public static string Problem(string code, string notAllowed) => code switch
        {
            ApiErrorCodes.UnknownPlayer => "There is nobody with that name.",
            ApiErrorCodes.Blocked => "That is not possible with this player.",
            ApiErrorCodes.PartyFull => "The party is full.",
            ApiErrorCodes.NotLeader => "Only the leader of the party can do that.",
            ApiErrorCodes.NotReady => "Somebody is not ready yet.",
            ApiErrorCodes.NotAllowed => notAllowed,
            ApiErrorCodes.UnknownCharacter => NeedsCharacter,
            ApiErrorCodes.ServerOffline => "The game server is not running right now.",
            _ => MenuText.Of(code),
        };

        public static string Name(string characterName) => string.IsNullOrEmpty(characterName) ? "(no character)" : characterName;

        public static string Where(bool online, bool inWorld) => inWorld ? "in the game" : online ? "in the menu" : "offline";

        public static string Member(PartyMemberDto member) =>
            member.inWorld ? "in the game" : !member.online ? "offline" : member.ready ? "ready" : "not ready";

        /// <summary>Somebody who waits in the menu and has not pressed Ready: the party cannot start. The leader needs no Ready.</summary>
        public static bool HoldsUp(PartyDto party, PartyMemberDto member) =>
            member.online && !member.inWorld && !member.ready && member.accountId != party.leaderAccountId;

        /// <summary>What the player has to know about the start.</summary>
        /// <param name="me">The player's account.</param>
        public static string Start(PartyDto party, string me)
        {
            var waiting = new List<string>();
            var away = new List<string>();
            var leader = "the leader";
            foreach (var member in party.members)
            {
                if (member.accountId == party.leaderAccountId)
                {
                    leader = Name(member.characterName);
                }

                var holdsUp = HoldsUp(party, member);
                if (member.accountId == me)
                {
                    if (holdsUp)
                    {
                        return "Press Ready when you want to go in together.";
                    }
                }
                else if (holdsUp)
                {
                    waiting.Add(Name(member.characterName));
                }
                else if (!member.online && !member.inWorld)
                {
                    away.Add(Name(member.characterName));
                }
            }

            return waiting.Count > 0 ? $"Waiting for {All(waiting)} to be ready."
                : party.leaderAccountId != me ? $"Waiting for {leader} to start."
                : away.Count > 0 ? $"{All(away)} {(away.Count == 1 ? "is" : "are")} offline. You can start without them."
                : "You can start.";
        }

        public static string Invitation(string from) => $"{Name(from)} invites you to a party. Press P.";

        public static string Request(string from) => $"{Name(from)} wants to be your friend. Press P.";

        public static string Split(string name, int seconds) =>
            $"{name} is not in your party any more.\nIn {Math.Max(1, seconds)} {(seconds <= 1 ? "second" : "seconds")} you can hurt each other.";

        public static string Distance(int metres) => metres < 0 ? string.Empty : metres.ToString(CultureInfo.InvariantCulture) + " m";

        private static string All(List<string> names) =>
            names.Count == 1 ? names[0] : string.Join(", ", names.GetRange(0, names.Count - 1)) + " and " + names[names.Count - 1];
    }
}
