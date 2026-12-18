using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Net.Combat
{
    /// <summary>Server: a feature's say in who can be hurt (safe zones, parties, god mode).</summary>
    public interface IDamageRule
    {
        /// <summary>
        /// False = this hit on a player never happened: no damage, no worn armor, no hit marker. Find both players by entity id
        /// (<see cref="PlayerDirectory.TryGetEntity"/>): a body outlives its client. Only a question: remember nothing here,
        /// another rule may still say no. What a hit leaves behind belongs in <see cref="Landed"/>.
        /// </summary>
        bool Allows(in ShotHit hit);

        /// <summary>Every rule said yes, so the hit happened (also when armor leaves nothing of it): remember what it means.</summary>
        void Landed(in ShotHit hit);

        /// <summary>False = zombies take no notice of the player standing at <paramref name="feet"/>.</summary>
        bool IsPrey(int entityId, Vector3 feet);
    }

    /// <summary>
    /// Server: every rule there is. One "no" is enough, and only when all of them said yes is every rule told that the hit
    /// landed, so their order never matters. Without rules everything is allowed. A rule that throws says "no": nobody dies
    /// of a mistake in it; one that throws when told only misses that one hit. Main thread only; do not add or remove one
    /// from inside a rule.
    /// </summary>
    public static class DamageRules
    {
        private static readonly List<IDamageRule> Rules = new List<IDamageRule>();
        private static readonly HashSet<IDamageRule> Broken = new HashSet<IDamageRule>(); // told once each

        public static void Add(IDamageRule rule)
        {
            if (rule != null && !Rules.Contains(rule))
            {
                Rules.Add(rule);
            }
        }

        public static void Remove(IDamageRule rule) => Rules.Remove(rule);

        public static bool Allows(in ShotHit hit)
        {
            for (var i = 0; i < Rules.Count; i++)
            {
                try
                {
                    if (!Rules[i].Allows(hit))
                    {
                        return false;
                    }
                }
                catch (Exception wrong)
                {
                    Tell(Rules[i], wrong);
                    return false;
                }
            }

            for (var i = 0; i < Rules.Count; i++)
            {
                try
                {
                    Rules[i].Landed(hit);
                }
                catch (Exception wrong)
                {
                    Tell(Rules[i], wrong);
                }
            }

            return true;
        }

        public static bool IsPrey(int entityId, Vector3 feet)
        {
            for (var i = 0; i < Rules.Count; i++)
            {
                try
                {
                    if (!Rules[i].IsPrey(entityId, feet))
                    {
                        return false;
                    }
                }
                catch (Exception wrong)
                {
                    Tell(Rules[i], wrong);
                    return false;
                }
            }

            return true;
        }

        private static void Tell(IDamageRule rule, Exception wrong)
        {
            if (Broken.Add(rule))
            {
                Debug.LogException(wrong);
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Rules.Clear();
            Broken.Clear();
        }
    }
}
