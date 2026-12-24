using System;
using System.Collections.Generic;
using System.Linq;
using Game.Contracts.Content;
using Game.Net;
using Object = UnityEngine.Object;
using ScriptableObject = UnityEngine.ScriptableObject;

namespace Game.Weapons
{
    /// <summary>
    /// Makes a new version of the weapon numbers from those in play (ADR 045): changed by an admin, or as they were in an older
    /// version. It only prepares what is sent to the API. The running game keeps its numbers until the server starts again
    /// (ADR 040 P5), so nothing here touches them, and every copy is thrown away, also when the numbers are refused.
    /// </summary>
    public static class WeaponPublishing
    {
        /// <summary>Everybody can read who published a version, so it is no name. The API writes its own words over it.</summary>
        private const string Publisher = "in the game";

        /// <returns>Null = refused; <paramref name="problems"/> says why, in plain words with the name of the weapon.</returns>
        public static PublishContentRequest FromChanges(IReadOnlyList<WeaponChange> changes, List<string> problems) =>
            Make(copy => WeaponTuning.Apply(copy, changes, problems), problems);

        /// <summary>
        /// The numbers of an older version. A weapon that is newer than the version keeps its numbers: its place in the list is a
        /// number on the wire, so it cannot go.
        /// </summary>
        /// <returns>Null = refused; <paramref name="problems"/> says why, in plain words.</returns>
        public static PublishContentRequest BackTo(ContentSnapshotResponse old, List<string> problems) =>
            Make(copy => Merge(old, copy, problems), problems);

        /// <summary>The numbers in play as they are: what a server stores before the very first change, so that there is a way back.</summary>
        public static PublishContentRequest OfBuild()
        {
            var request = WeaponContentMapper.ToPublishRequest(WeaponCatalog.Active, string.Empty, Publisher);
            request.baseVersionId = 0; // the build may remember a version of another database, and this one is empty
            return request;
        }

        /// <summary>What this version changes in the numbers in play, in the words of the list of differences.</summary>
        public static List<ContentDifference> WhatChanges(PublishContentRequest request) =>
            ContentDifferences.Between(ContentDifferences.Mine(WeaponCatalog.Active), AsVersion(request));

        private static PublishContentRequest Make(Func<WeaponCatalog, bool> change, List<string> problems)
        {
            var active = WeaponCatalog.Active;
            if (active == null)
            {
                problems.Add("There are no weapons in this game.");
                return null;
            }

            var copy = PublishedCatalog.Copy(active);
            try
            {
                if (!change(copy))
                {
                    return null;
                }

                if (copy.ComputeHash() == active.ComputeHash())
                {
                    problems.Add("Nothing would change: the game has these numbers already.");
                    return null;
                }

                var request = WeaponContentMapper.ToPublishRequest(copy, string.Empty, Publisher);
                request.baseVersionId = RunningWeapons.Version; // the API refuses it when somebody published a newer one
                var refused = new List<string>();
                if (RunningWeapons.Check(AsVersion(request), refused))
                {
                    return request;
                }

                problems.AddRange(refused.Select(p => WeaponWords.Plain(p, copy).ToString()).Distinct());
                return null;
            }
            finally
            {
                PublishedCatalog.Drop(copy);
            }
        }

        /// <summary>As the API would answer after it was published. The number of the version is not known yet; any but 0 will do.</summary>
        private static ContentSnapshotResponse AsVersion(PublishContentRequest request) => new ContentSnapshotResponse
        {
            version = new ContentVersionDto { id = 1, contentHash = request.contentHash }, schemaVersion = request.schemaVersion,
            weapons = request.weapons, ammo = request.ammo, rules = request.rules,
        };

        private static bool Merge(ContentSnapshotResponse old, WeaponCatalog copy, List<string> problems)
        {
            if (old?.version == null || old.weapons == null || old.ammo == null || old.rules == null)
            {
                problems.Add("The older version did not arrive complete.");
                return false;
            }

            var before = problems.Count;
            foreach (var name in old.weapons.Where(w => copy.FindWeapon(w?.id) == null).Select(w => w?.displayName)
                         .Concat(old.ammo.Where(a => copy.FindAmmo(a?.id) == null).Select(a => a?.displayName)))
            {
                problems.Add($"Version {old.version.id} has \"{name}\", which this build of the game does not have.");
            }

            if (problems.Count > before)
            {
                return false;
            }

            var unknown = new List<string>();
            WeaponContentMapper.Apply(old.rules, copy.Rules, unknown);
            if (old.schemaVersion != ContentSchema.Version || unknown.Count > 0 || !IsWhole(old, copy))
            {
                problems.Add($"Version {old.version.id} was made for another build of the game, so its numbers cannot be used any more.");
                return false;
            }

            foreach (var weapon in old.weapons)
            {
                PublishedCatalog.ApplyNumbers(weapon, copy.FindWeapon(weapon.id), unknown);
            }

            foreach (var ammo in old.ammo)
            {
                PublishedCatalog.ApplyNumbers(ammo, copy.FindAmmo(ammo.id));
            }

            return true;
        }

        /// <summary>
        /// Do its numbers make the hash it was published with? A number that is newer than the version would arrive as 0, and
        /// nobody would notice. <paramref name="copy"/> has the version's rules already.
        /// </summary>
        private static bool IsWhole(ContentSnapshotResponse old, WeaponCatalog copy)
        {
            var weapons = Array.ConvertAll(old.weapons, _ => ScriptableObject.CreateInstance<WeaponDefinition>());
            var ammo = Array.ConvertAll(old.ammo, _ => ScriptableObject.CreateInstance<AmmoDefinition>());
            try
            {
                for (var i = 0; i < weapons.Length; i++)
                {
                    WeaponContentMapper.Apply(old.weapons[i], weapons[i], null);
                }

                for (var i = 0; i < ammo.Length; i++)
                {
                    WeaponContentMapper.Apply(old.ammo[i], ammo[i]);
                }

                return StableHash.Format(WeaponCatalog.ComputeHash(weapons, ammo, copy.BakeRules())) == old.version.contentHash;
            }
            finally
            {
                foreach (var made in weapons.Cast<Object>().Concat(ammo))
                {
                    Object.DestroyImmediate(made);
                }
            }
        }
    }
}
