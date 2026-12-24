using System;
using System.Collections.Generic;
using System.Globalization;
using Game.Contracts.Api;
using Game.Contracts.GameServer;
using Game.Net;
using UnityEngine;

namespace Game.Inventory.Match
{
    /// <summary>
    /// Asks the API again and again how the players in this run stand: role, party, mute, ban and blocks change while they play. With
    /// no answer everybody keeps what was said last.
    /// </summary>
    internal sealed class StandingPoll
    {
        public const double Seconds = 2d;

        private readonly IRunApi _api;
        private readonly PlayerDirectory _players;
        private readonly Action<int> _banned;
        private double _next;
        private bool _asking;
        private int _asked; // how many had come in when the API was asked
        private bool _warned;

        /// <param name="banned">Gets the client id of a player that may not play any more.</param>
        public StandingPoll(IRunApi api, PlayerDirectory players, Action<int> banned)
        {
            _api = api;
            _players = players;
            _banned = banned;
        }

        /// <param name="now">Seconds.</param>
        public void Tick(double now)
        {
            if (_asking || now < _next || _players.All.Count == 0)
            {
                return;
            }

            _asking = true;
            _asked = _players.Joins;
            _next = now + Seconds;
            _api.Get<RunPlayersResponse>(ApiRoutes.GameServerPlayers, OnAnswer);
        }

        private void OnAnswer(int status, RunPlayersResponse answer, string code)
        {
            _asking = false;
            if (answer?.players == null)
            {
                if (status != 0 && !_warned)
                {
                    _warned = true; // once: an older API answers like this for ever
                    Debug.LogWarning($"[Save] the API does not say how the players stand: {status} {code}");
                }

                return;
            }

            foreach (var player in answer.players)
            {
                if (!Guid.TryParse(player.characterId, out var character))
                {
                    continue;
                }

                var standing = Read(player);
                _players.SetStanding(character, standing, _asked);
                if (standing.BannedUntilUtc > DateTime.UtcNow && _players.TryGetCharacter(character, out var here) && here.ClientId >= 0)
                {
                    _banned(here.ClientId);
                }
            }
        }

        /// <summary>The contract's words as the game uses them. What is missing or unknown makes an ordinary player.</summary>
        public static PlayerStanding Read(PlayerStandingDto standing) => standing == null
            ? default
            : new PlayerStanding
            {
                Role = standing.role == PlayerRoles.Admin ? PlayerRole.Admin : PlayerRole.Player,
                Party = Guid.TryParse(standing.partyId, out var party) ? party : Guid.Empty,
                MutedUntilUtc = Time(standing.mutedUntil),
                BannedUntilUtc = Time(standing.bannedUntil),
                ApartFrom = Characters(standing.apartFrom),
            };

        private static Guid[] Characters(string[] ids)
        {
            if (ids == null || ids.Length == 0)
            {
                return null;
            }

            var characters = new List<Guid>(ids.Length);
            foreach (var id in ids)
            {
                if (Guid.TryParse(id, out var character))
                {
                    characters.Add(character);
                }
            }

            return characters.Count > 0 ? characters.ToArray() : null;
        }

        private static DateTime Time(string text) =>
            DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time)
                ? time
                : default;
    }
}
