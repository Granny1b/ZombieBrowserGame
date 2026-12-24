using System.Linq;
using Game.DevTools.Editor;
using Game.Inventory;
using Game.Inventory.Editor;
using Game.Net.Combat;
using Game.Weapons;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.DevTools.WeaponCreator
{
    /// <summary>What the weapon is: its name, its type, where it is carried, its weight and its noise.</summary>
    internal sealed class BasicsTab : WeaponTab
    {
        private static readonly WeaponSlot[] GunSlots = { WeaponSlot.Primary, WeaponSlot.Sidearm };

        public BasicsTab(WeaponCreatorWindow window)
            : base(window)
        {
        }

        protected override void Build()
        {
            var page = Scroll();
            var basics = ToolUi.Section("The weapon");
            var name = new TextField { isDelayed = true };
            name.RegisterValueChangedCallback(e =>
            {
                if (e.newValue.Trim().Length > 0)
                {
                    Window.Change("Rename Weapon", () => Weapon.DisplayName = e.newValue.Trim());
                }

                name.SetValueWithoutNotify(Weapon.DisplayName);
            });
            OnShow(() => name.SetValueWithoutNotify(Weapon.DisplayName));
            basics.Add(ToolUi.Field("Name", name, "What players read in the game."));

            if (Weapon.IsMelee)
            {
                basics.Add(ToolUi.Field("Type", new Label(WeaponWords.Type(Weapon.Class))));
                basics.Add(ToolUi.Field("Where it is carried", new Label(WeaponWords.Carried(Weapon.Slot))));
                basics.Add(ToolUi.Note("A melee weapon cannot become a gun. To make a gun, use \"New weapon...\" and start from a gun."));
            }
            else
            {
                var types = WeaponWords.Types.Where(t => WeaponEdits.CanBecome(Weapon, t)).ToArray();
                basics.Add(Choice("Type", types, WeaponWords.Type, () => Weapon.Class, t => WeaponEdits.SetType(Weapon, t),
                    "Changes the crosshair and the place where it is carried."));
                basics.Add(Choice("Where it is carried", GunSlots, WeaponWords.Carried,
                    () => Weapon.Slot == WeaponSlot.Secondary ? WeaponSlot.Primary : Weapon.Slot, s => Weapon.Slot = s));
                basics.Add(ToolUi.Note("A gun cannot become a melee weapon. To make one, use \"New weapon...\" and start from a melee weapon."));
            }

            page.Add(basics);

            var world = ToolUi.Section("In the world");
            world.Add(Number("Weight", "kg", 0f, ItemCatalog.MaxWeightGrams / 1000f,
                () => (WeaponItemSync.Find(Weapon.Id)?.WeightGrams ?? 0) / 1000f,
                kg => WeaponItemSync.SetWeight(Weapon, Mathf.RoundToInt(kg * 1000f)), "How heavy it is to carry."));
            world.Add(Number("Noise", "m", 0f, 1000f, () => Weapon.NoiseRadiusCm / 100f, m => Weapon.NoiseRadiusCm = Mathf.RoundToInt(m * 100f),
                "An ordinary zombie hears it at up to 40 % of this, some kinds at 60 %. 0 = silent for them."));
            page.Add(world);
        }
    }
}
