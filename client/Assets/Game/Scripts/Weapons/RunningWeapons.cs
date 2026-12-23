using System;
using System.Collections.Generic;
using Game.Contracts.Content;
using Game.Net;

namespace Game.Weapons
{
    /// <summary>
    /// Which weapon numbers this process plays with (ADR 040): the build's, or those of a published version. The only place
    /// that changes <see cref="WeaponCatalog.Active"/> while the game runs, together with what the join compares, so the
    /// numbers and their hash can never be of two versions. Whoever keeps something worked out of the catalog keeps the
    /// catalog beside it and compares.
    /// </summary>
    public static class RunningWeapons
    {
        private static WeaponCatalog _build;
        private static Func<WeaponCatalog, IEnumerable<string>> _moreChecks;

        /// <summary>The published version in use; 0 = the numbers of the build.</summary>
        public static long Version { get; private set; }

        /// <summary>The game starts: these are the build's numbers. Null = a scene without weapons.</summary>
        /// <param name="moreChecks">What else must accept a version before it is used: the items, which know weapons but not the other way round.</param>
        public static void Begin(WeaponCatalog build, Func<WeaponCatalog, IEnumerable<string>> moreChecks = null)
        {
            _build = build;
            _moreChecks = moreChecks;
            UseBuild();
        }

        public static void UseBuild() => Set(_build, 0);

        /// <returns>False = nothing changed; <paramref name="problems"/> says why.</returns>
        public static bool TryUse(ContentSnapshotResponse snapshot, List<string> problems)
        {
            var next = PublishedCatalog.TryMake(_build, snapshot, problems, _moreChecks);
            if (next == null)
            {
                return false;
            }

            // The copy before stays: a part of the game that still draws with it must not find it gone. It is a few kilobytes,
            // and there is one only when a server came back with other numbers.
            Set(next, snapshot.version.id);
            return true;
        }

        private static void Set(WeaponCatalog catalog, long version)
        {
            Version = version;
            WeaponCatalog.SetActive(catalog);
            SharedContent.Set("weapons", catalog != null ? catalog.ComputeHash() : 0u);
            SharedContent.Set("kit", catalog != null && catalog.StarterKit != null ? catalog.StarterKit.ComputeHash() : 0u);
        }
    }
}
