using System;
using System.Collections.Generic;
using System.Linq;
using Game.Core;
using Game.DevTools.Editor;
using Game.Inventory;
using Game.Inventory.Editor;
using Game.UI;
using Game.Weapons;
using Game.Zombies;
using UnityEditor;

namespace Game.DevTools.ModelManager
{
    /// <summary>What a model must be able to do in its place.</summary>
    public enum ModelNeed
    {
        /// <summary>Can only be looked at here.</summary>
        LookOnly,
        Weapon,
        Player,
        Zombie,

        /// <summary>A zombie whose helmet can be shot off.</summary>
        Soldier,
        Person,
        Prop,
        Glass,
        Shatter,
        Blood,
        Stain,
        Icon,
    }

    /// <summary>One thing the game shows by an id, with a name for people.</summary>
    public sealed class ModelSlot
    {
        public string Id;
        public string Group;
        public string Name;
        public string Help = string.Empty;
        public ModelNeed Need;

        /// <summary>For <see cref="ModelNeed.Weapon"/>: the weapon. Several weapons can share one model.</summary>
        public WeaponDefinition Weapon;

        /// <summary>For an icon the Weapon Creator made: it belongs to this weapon alone.</summary>
        public bool IsOwnIcon;
    }

    /// <summary>
    /// Every model the game looks up by id, in groups (ADR 030 M1). The list is made from the game's content and from what the
    /// registries hold, so a new weapon, zombie or item is on it by itself.
    /// </summary>
    public static class ModelSlots
    {
        public const string Weapons = "Weapons", Player = "Player", Zombies = "Zombies", SafeZone = "Safe zone", Glass = "Glass",
            Effects = "Effects", Icons = "Icons", Other = "Other";

        public static readonly string[] Groups = { Weapons, Player, Zombies, SafeZone, Glass, Effects, Icons, Other };

        private const string CommittedPath = "Assets/Game/Content/AssetRegistry.asset";

        /// <summary>The ids that are written in the code, with their names.</summary>
        private static readonly (string Id, string Group, string Name, ModelNeed Need, string Help)[] Known =
        {
            (AssetRegistry.PlayerCharacterId, Player, "The player's character", ModelNeed.Player,
                "Everybody plays this one. The size for hits stays the same, whatever it looks like."),
            ("npc.quest_giver", SafeZone, "Quest giver", ModelNeed.Person, "Stands in the safe zone and gives missions."),
            ("prop.stash", SafeZone, "Stash chest", ModelNeed.Prop, "Where players keep their things. What one bumps into stays the same size."),
            ("glass.shop_double_01", Glass, "Shop window", ModelNeed.Glass, "The panes that players and zombies can break."),
            ("fx.glass.shop_double_01", Glass, "Shop window, breaking", ModelNeed.Shatter, "The flying pieces."),
            ("fx.blood.graze", Effects, "Blood, light hit", ModelNeed.Blood, string.Empty),
            ("fx.blood.burst", Effects, "Blood, hard hit", ModelNeed.Blood, string.Empty),
            ("fx.blood.sever", Effects, "Blood, limb comes off", ModelNeed.Blood, string.Empty),
            ("fx.blood.dribble", Effects, "Blood, dripping", ModelNeed.Blood, string.Empty),
            ("fx.blood.splash", Effects, "Blood, on the ground", ModelNeed.Blood, string.Empty),
            ("fx.blood.sparks", Effects, "Sparks from a helmet", ModelNeed.Blood, string.Empty),
            ("decal.blood.pool", Effects, "Blood stain, pool", ModelNeed.Stain, string.Empty),
            ("decal.blood.starburst", Effects, "Blood stain, star", ModelNeed.Stain, string.Empty),
            ("decal.blood.castoff", Effects, "Blood stain, thrown", ModelNeed.Stain, string.Empty),
            ("decal.blood.runoff", Effects, "Blood stain, running down", ModelNeed.Stain, string.Empty),
            ("decal.blood.drips", Effects, "Blood stain, drops", ModelNeed.Stain, string.Empty),
            (HudSkinIds.FieldKit, Other, "The game's screen (health, ammo, quick keys)", ModelNeed.LookOnly, "Made of many pictures, so it is not switched here."),
            ("ui.map.look", Other, "The map's frame and signs", ModelNeed.LookOnly, "Made of many pictures, so it is not switched here."),
            ("ui.map.aldervale", Other, "The map's picture of the island", ModelNeed.LookOnly, "Made from the island itself."),
        };

        public static AssetRegistry Committed => AssetDatabase.LoadAssetAtPath<AssetRegistry>(CommittedPath);

        public static AssetRegistry Local => AssetDatabase.LoadAssetAtPath<AssetRegistry>(LocalAssetRegistrySetup.RegistryPath);

        /// <summary>The list as it is in the project now.</summary>
        public static List<ModelSlot> All()
        {
            var (items, weapons) = ItemContentGenerator.LoadItems();
            var zombies = AssetDatabase.FindAssets("t:" + nameof(ZombieDefinition), new[] { "Assets/Game/Content" })
                .Select(guid => AssetDatabase.LoadAssetAtPath<ZombieDefinition>(AssetDatabase.GUIDToAssetPath(guid)));
            return List(weapons, items, zombies, Committed, Local);
        }

        /// <summary>The same from any content.</summary>
        public static List<ModelSlot> List(WeaponCatalog weapons, ItemCatalogDefinition items, IEnumerable<ZombieDefinition> zombies,
            AssetRegistry committed, AssetRegistry local)
        {
            var slots = new List<ModelSlot>();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            void Add(ModelSlot slot)
            {
                if (!string.IsNullOrEmpty(slot.Id) && ids.Add(slot.Id))
                {
                    slots.Add(slot);
                }
            }

            foreach (var weapon in weapons != null ? weapons.Weapons.Where(w => w != null) : Enumerable.Empty<WeaponDefinition>())
            {
                // By the weapon's own id, not its model's: two weapons with one look are two lines.
                Add(new ModelSlot { Id = weapon.Id, Group = Weapons, Name = weapon.DisplayName, Need = ModelNeed.Weapon, Weapon = weapon });
                ids.Add(weapon.ModelId);
                ids.Add(WeaponModelSetup.OwnModelId(weapon));
            }

            foreach (var known in Known)
            {
                Add(new ModelSlot { Id = known.Id, Group = known.Group, Name = known.Name, Need = known.Need, Help = known.Help });
            }

            foreach (var zombie in zombies.Where(z => z != null).OrderBy(z => z.AssetId, StringComparer.Ordinal))
            {
                var soldier = zombie.Settings.HelmetHits > 0;
                Add(new ModelSlot
                {
                    Id = zombie.AssetId, Group = Zombies, Name = zombie.DisplayName, Need = soldier ? ModelNeed.Soldier : ModelNeed.Zombie,
                    Help = soldier ? "A soldier: its helmet can be shot off." : "Its limbs can be shot off.",
                });
            }

            foreach (var item in items != null ? items.Items.Where(i => i != null) : Enumerable.Empty<ItemDefinition>())
            {
                Add(new ModelSlot
                {
                    Id = item.IconId, Group = Icons, Name = item.DisplayName, Need = ModelNeed.Icon, Help = "The picture in the inventory and on the screen.",
                    IsOwnIcon = !LocalHudSetup.IsFixedIcon(item.IconId),
                });
            }

            // Whatever else is there: only what has something to show (sounds and movements are in the registry too).
            foreach (var entry in new[] { committed, local }.Where(r => r != null).SelectMany(r => r.Entries).Where(e => e != null && e.Prefab != null))
            {
                Add(new ModelSlot { Id = entry.Id, Group = Other, Name = entry.Id, Need = ModelNeed.LookOnly, Help = "The Model Manager does not know what this is for yet." });
            }

            return slots.OrderBy(s => Array.IndexOf(Groups, s.Group)).ToList();
        }
    }
}
