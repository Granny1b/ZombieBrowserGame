using System;
using System.Collections.Generic;
using System.Linq;
using Game.Net;
using Game.Net.Combat;
using UnityEngine;

namespace Game.SafeZone.Server
{
    /// <summary>
    /// Nobody is hurt in a safe zone, and nobody is hurt from inside one (ADR 020 Z1). The weapon step already stops a player
    /// who stands inside; this is for everything that is under way: old shots, projectiles, zombies.
    /// </summary>
    public sealed class SafeZoneRule : IDamageRule
    {
        /// <summary>From here on the old ones are thrown out first.</summary>
        private const int MaxKept = 256;

        private readonly FindPlayerPlace _find;
        private readonly Func<double> _now;
        private readonly float _hurtSeconds;

        // By character: entity ids are used again, and dying or joining again must not wash anybody clean.
        private readonly Dictionary<Guid, double> _hurtAt = new Dictionary<Guid, double>();

        public SafeZoneRule(FindPlayerPlace find, Func<double> now, float hurtSeconds)
        {
            _find = find;
            _now = now;
            _hurtSeconds = hurtSeconds;
        }

        public bool Allows(in ShotHit hit)
        {
            if (hit.AttackerClientId == KillFeed.WaterClientId)
            {
                return true; // a zone has no height: whoever fell through the ground below it would fall for ever
            }

            if (MapInfo.IsSafe(hit.Origin))
            {
                return false;
            }

            // Where it is now: it has got there, however old the shot is. Where it was hit: it was inside when the shot was
            // fired, and has stepped out since.
            var inside = MapInfo.IsSafe(hit.VictimFeet) || _find(hit.VictimId, out var feet) && MapInfo.IsSafe(feet);
            return !inside || HasHurt(hit.VictimId);
        }

        public void Landed(in ShotHit hit)
        {
            // Bleeding carries the id of whoever started it (ADR 023 S5): every 2 s of it is no new attack by them.
            if (hit.Kind != ShotKind.Survival)
            {
                Remember(hit);
            }
        }

        public bool IsPrey(int entityId, Vector3 feet) => !MapInfo.IsSafe(feet);

        private bool HasHurt(int entityId) =>
            _hurtSeconds > 0f && PlayerServices.Directory.TryGetEntity(entityId, out var player) &&
            _hurtAt.TryGetValue(player.Character, out var at) && _now() - at < _hurtSeconds;

        private void Remember(in ShotHit hit)
        {
            var all = PlayerServices.Directory;
            if (_hurtSeconds <= 0f || hit.AttackerId == hit.VictimId || !all.TryGetEntity(hit.AttackerId, out var attacker) ||
                !all.TryGetEntity(hit.VictimId, out var victim) || all.AreTogether(attacker, victim))
            {
                return; // a zombie, or a party: their shots at each other do nothing
            }

            // The attack counts, also when armor leaves nothing of it; one that another rule refused never happened.
            var now = _now();
            if (_hurtAt.Count >= MaxKept && !_hurtAt.ContainsKey(attacker.Character))
            {
                foreach (var old in _hurtAt.Where(h => now - h.Value >= _hurtSeconds).Select(h => h.Key).ToList())
                {
                    _hurtAt.Remove(old);
                }
            }

            _hurtAt[attacker.Character] = now;
        }
    }
}
