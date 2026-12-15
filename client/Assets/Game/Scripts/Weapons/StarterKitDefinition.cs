using System;
using System.Collections.Generic;
using Game.Net;
using Game.Net.Combat;
using UnityEngine;

namespace Game.Weapons
{
    /// <summary>
    /// The dev loadout every player spawns with in Phase 3 (ADR 005 W10, W29): one weapon per slot and a starting
    /// reserve per ammo id. Shared prediction input: the server and the owner each build the spawn loadout from their own
    /// copy (<see cref="TryBuild"/> in <c>FishNetPredictedMotor.OnStartNetwork</c>; nothing sends it), and only the
    /// active <c>WeaponState</c> is reconciled, so both builds must hold the same kit. Its own hash
    /// (<see cref="ComputeHash"/>) is logged next to the weapon content hash in the <c>[Defs]</c> line (review det-1). It
    /// is not part of the published content hash (it is not published content). Phase 4 replaces it with real
    /// inventories sent by the server.
    /// </summary>
    [CreateAssetMenu(menuName = "Game/Weapons/Starter Kit", fileName = "StarterKit")]
    public sealed class StarterKitDefinition : ScriptableObject
    {
        /// <summary>Reserve rounds of one ammo id.</summary>
        [Serializable]
        public struct AmmoReserve
        {
            public AmmoDefinition Ammo;

            [Tooltip("Rounds in the reserve at spawn (besides the loaded magazines).")]
            public int Rounds;
        }

        public WeaponDefinition Primary;
        public WeaponDefinition Secondary;
        public WeaponDefinition Sidearm;
        public WeaponDefinition Melee;

        [Tooltip("The slot equipped at spawn.")]
        public WeaponSlot StartSlot = WeaponSlot.Primary;

        public AmmoReserve[] Reserves = Array.Empty<AmmoReserve>();

        public WeaponDefinition Get(WeaponSlot slot) => slot switch
        {
            WeaponSlot.Primary => Primary,
            WeaponSlot.Secondary => Secondary,
            WeaponSlot.Sidearm => Sidearm,
            _ => Melee,
        };

        /// <summary>Starting reserve of <paramref name="ammoId"/> (0 when the kit lists none).</summary>
        public int ReserveOf(string ammoId)
        {
            var total = 0;
            foreach (var reserve in Reserves ?? Array.Empty<AmmoReserve>())
            {
                if (reserve.Ammo != null && reserve.Ammo.Id == ammoId)
                {
                    total += reserve.Rounds;
                }
            }

            return total;
        }

        /// <summary>
        /// The loadout and weapon state a player spawns with (ADR 005 W10): each slot's weapon baked with
        /// <paramref name="catalog"/>'s rules and its ammo, a full magazine, the kit's reserve of its ammo id (slots that
        /// load the same ammo share it), the <see cref="StartSlot"/> equipped and ready. Server and owner build the same
        /// values from the same assets, so the first reconcile matches. False (unarmed) when nothing is in the kit.
        /// </summary>
        public bool TryBuild(WeaponCatalog catalog, out WeaponLoadout loadout, out WeaponState weapon) =>
            TryBuild(catalog, NoOverride, out loadout, out weapon);

        /// <summary>No weapon override (<see cref="TryBuild(WeaponCatalog,int,out WeaponLoadout,out WeaponState)"/>).</summary>
        public const int NoOverride = -1;

        /// <summary>
        /// The kit slot a weapon override goes into (ADR 005 round 2, <c>-botWeapon</c>): sidearms and melee weapons into
        /// their own slot; a long gun into the long-gun slot whose kit weapon has the same class (the shotgun replaces the
        /// kit's shotgun), else the primary slot. -1 for null.
        /// </summary>
        public int OverrideSlot(WeaponDefinition weapon)
        {
            if (weapon == null)
            {
                return -1;
            }

            if (weapon.Slot == WeaponSlot.Sidearm || weapon.Slot == WeaponSlot.Melee)
            {
                return (int)weapon.Slot;
            }

            var secondary = Get(WeaponSlot.Secondary);
            var primary = Get(WeaponSlot.Primary);
            return secondary != null && secondary.Class == weapon.Class && (primary == null || primary.Class != weapon.Class)
                ? (int)WeaponSlot.Secondary
                : (int)WeaponSlot.Primary;
        }

        /// <summary>
        /// <see cref="TryBuild(WeaponCatalog,out WeaponLoadout,out WeaponState)"/> with the catalog weapon at
        /// <paramref name="overrideWeaponIndex"/> (wire index; <see cref="NoOverride"/> or out of range = none) in its
        /// <see cref="OverrideSlot"/>, equipped at spawn (a dev loadout for exercising every weapon with bots, ADR 005
        /// round 2). Its reserve is the kit's reserve of its ammo id, like any slot. The server decides the override and
        /// tells the owner (a SyncVar on the player), so both build the same loadout.
        /// </summary>
        public bool TryBuild(WeaponCatalog catalog, int overrideWeaponIndex, out WeaponLoadout loadout, out WeaponState weapon)
        {
            loadout = default;
            weapon = default;
            if (catalog == null)
            {
                return false;
            }

            var weapons = catalog.Weapons ?? Array.Empty<WeaponDefinition>();
            var replacement = overrideWeaponIndex >= 0 && overrideWeaponIndex < weapons.Length ? weapons[overrideWeaponIndex] : null;
            var replacedSlot = OverrideSlot(replacement);
            for (var slot = WeaponSlot.Primary; slot <= WeaponSlot.Melee; slot++)
            {
                var definition = (int)slot == replacedSlot ? replacement : Get(slot);
                if (definition == null)
                {
                    continue;
                }

                var settings = catalog.Bake(definition);
                var ammoKey = settings.MagazineSize > 0 ? IndexOfAmmo(catalog, definition.AmmoId) : -1;
                var reserve = settings.MagazineSize > 0 ? ReserveOf(definition.AmmoId) : 0;
                loadout.Set((int)slot, WeaponSlotLoadout.Of(settings, settings.MagazineSize, reserve, ammoKey,
                    catalog.IndexOf(definition.Id)));
            }

            var wanted = replacedSlot >= 0 ? replacedSlot : (int)StartSlot;
            var start = loadout.Has(wanted) ? wanted : loadout.CycleSlot(wanted, 1);
            if (!loadout.Has(start))
            {
                return false;
            }

            var active = loadout.Get(start);
            weapon = WeaponState.Spawn((WeaponSlot)start, active.Settings, active.Magazine);
            return true;
        }

        private static int IndexOfAmmo(WeaponCatalog catalog, string ammoId)
        {
            var ammo = catalog.Ammo ?? Array.Empty<AmmoDefinition>();
            for (var i = 0; i < ammo.Length; i++)
            {
                if (ammo[i] != null && ammo[i].Id == ammoId)
                {
                    return i;
                }
            }

            return -1;
        }

        /// <summary>
        /// Stable hash of what the spawn loadout depends on besides the weapon content: the weapon id in each slot, the
        /// start slot and the reserve per ammo id (summed per id, sorted by id, so list order does not matter).
        /// </summary>
        public uint ComputeHash()
        {
            var h = StableHash.Begin();
            for (var slot = WeaponSlot.Primary; slot <= WeaponSlot.Melee; slot++)
            {
                var weapon = Get(slot);
                h = StableHash.Add(h, weapon != null ? weapon.Id ?? string.Empty : string.Empty);
            }

            h = StableHash.Add(h, (int)StartSlot);
            var totals = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (var reserve in Reserves ?? Array.Empty<AmmoReserve>())
            {
                if (reserve.Ammo == null)
                {
                    continue;
                }

                var id = reserve.Ammo.Id ?? string.Empty;
                totals.TryGetValue(id, out var rounds);
                totals[id] = rounds + reserve.Rounds;
            }

            h = StableHash.Add(h, totals.Count);
            foreach (var pair in totals)
            {
                h = StableHash.Add(StableHash.Add(h, pair.Key), pair.Value);
            }

            return h;
        }

        /// <summary>Long guns (Primary or Secondary weapons) go in either long-gun slot; sidearm and melee only in their own.</summary>
        public static bool Fits(WeaponSlot weaponSlot, WeaponSlot kitSlot) =>
            weaponSlot == kitSlot ||
            (weaponSlot == WeaponSlot.Primary || weaponSlot == WeaponSlot.Secondary) &&
            (kitSlot == WeaponSlot.Primary || kitSlot == WeaponSlot.Secondary);

        /// <summary>Problems (empty when fine): weapons in the wrong slot or missing from <paramref name="catalog"/>, bad reserves.</summary>
        public List<string> Validate(WeaponCatalog catalog)
        {
            var problems = new List<string>();
            for (var slot = WeaponSlot.Primary; slot <= WeaponSlot.Melee; slot++)
            {
                var weapon = Get(slot);
                if (weapon == null)
                {
                    continue;
                }

                if (!Fits(weapon.Slot, slot))
                {
                    problems.Add($"{slot}: {weapon.Id} is a {weapon.Slot} weapon.");
                }

                if (catalog != null && catalog.FindWeapon(weapon.Id) != weapon)
                {
                    problems.Add($"{slot}: {weapon.Id} is not in the catalog.");
                }
            }

            if (Get(StartSlot) == null)
            {
                problems.Add($"Start slot {StartSlot} is empty.");
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var reserve in Reserves ?? Array.Empty<AmmoReserve>())
            {
                if (reserve.Ammo == null)
                {
                    problems.Add("A reserve entry has no ammo.");
                    continue;
                }

                if (!seen.Add(reserve.Ammo.Id))
                {
                    problems.Add($"Ammo {reserve.Ammo.Id} is listed twice.");
                }

                if (reserve.Rounds < 0 || reserve.Rounds > ushort.MaxValue)
                {
                    problems.Add($"{reserve.Ammo.Id}: reserve {reserve.Rounds} must be 0..{ushort.MaxValue}.");
                }

                if (catalog != null && catalog.FindAmmo(reserve.Ammo.Id) != reserve.Ammo)
                {
                    problems.Add($"{reserve.Ammo.Id} is not in the catalog.");
                }
            }

            return problems;
        }
    }
}
