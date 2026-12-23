using System.Collections.Generic;
using UnityEngine;

namespace Game.Net.Combat
{
    /// <summary>
    /// How many of a shotgun's pellets arrive (ADR 037), worked out from the weapon's own spread and the player's hitboxes
    /// with the functions the server shoots with. For balance rules, charts and the firing range; it decides no hit.
    /// </summary>
    public static class PelletModel
    {
        /// <summary>Shots with different seeds; the same ones every time, so a weapon always gives the same answer.</summary>
        private const int Shots = 200;

        /// <summary>Nearer than this the eye is almost inside the target.</summary>
        private const int NearestCm = 100;

        /// <summary>An inspector asks for the same distances on every event; a chart asks for 160 of them.</summary>
        private const int MostRemembered = 4096;

        private static readonly Dictionary<(uint Weapon, uint Body, int DistanceCm), int> Known =
            new Dictionary<(uint Weapon, uint Body, int DistanceCm), int>();

        /// <summary>
        /// The share of the pellets that hit a standing player <paramref name="distanceCm"/> away, permille: a steady,
        /// aimed first shot at the middle of the body. 1000 for a single bullet.
        /// </summary>
        public static int HitPermille(in WeaponSettings settings, int distanceCm)
        {
            if (settings.PelletCount <= 1)
            {
                return 1000;
            }

            var cone = SpreadModel.ConeMillideg(settings, 0, aiming: true, crouched: false, 0);
            var key = (SpreadHash(settings, cone), HitboxLayout.Active.ComputeHash(), distanceCm);
            if (!Known.TryGetValue(key, out var permille))
            {
                if (Known.Count >= MostRemembered)
                {
                    Known.Clear();
                }

                permille = Shoot(settings, cone, distanceCm);
                Known.Add(key, permille);
            }

            return permille;
        }

        /// <summary>Everything of the weapon that <see cref="Shoot"/> reads.</summary>
        private static uint SpreadHash(in WeaponSettings settings, int cone)
        {
            var hash = StableHash.Add(StableHash.Add(StableHash.Begin(), settings.PelletCount), cone);
            hash = StableHash.Add(hash, settings.PelletJitterPermille);
            if (settings.PelletPattern != null)
            {
                foreach (var pellet in settings.PelletPattern)
                {
                    hash = StableHash.Add(StableHash.Add(hash, pellet.XPermille), pellet.YPermille);
                }
            }

            return hash;
        }

        private static int Shoot(in WeaponSettings settings, int cone, int distanceCm)
        {
            var target = new HitboxPose { Feet = new Vector3(0f, 0f, Mathf.Max(NearestCm, distanceCm) / 100f), Posture = Posture.Stand };
            var eye = HitboxLayout.Eye(Vector3.zero, Posture.Stand);
            var aim = (HitboxLayout.TorsoCentre(target) - eye).normalized;
            var farthest = target.Feet.z * 2f + 10f;
            var hits = 0;
            for (var shot = 0; shot < Shots; shot++)
            {
                var seed = SpreadModel.SharedSeed(0, (uint)shot);
                for (var pellet = 0; pellet < settings.PelletCount; pellet++)
                {
                    SpreadModel.PelletOffset(settings, cone, pellet, seed, seed, SpreadSeedMode.Shared, out var pitch, out var yaw);
                    if (HitboxLayout.Raycast(target, eye, AimMath.Turn(aim, pitch, yaw), farthest, out _, out _))
                    {
                        hits++;
                    }
                }
            }

            return hits * 1000 / (Shots * settings.PelletCount);
        }
    }
}
