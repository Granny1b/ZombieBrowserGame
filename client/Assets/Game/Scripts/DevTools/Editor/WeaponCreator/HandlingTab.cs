using System;
using System.Linq;
using Game.DevTools.Editor;
using Game.Net.Combat;
using Game.Weapons;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.DevTools.WeaponCreator
{
    /// <summary>How the weapon works in use: ammo, reload, recoil and accuracy, or the swing of a melee weapon; and how it feels.</summary>
    internal sealed class HandlingTab : WeaponTab
    {
        // Never down to nothing: a pattern without any kick could not be made stronger again.
        private const int WeakestPercent = 10;
        private const int StrongestPercent = 300;

        private const int MostShotsDrawn = 30;

        /// <summary>The recoil that counts as 100 %: as it was when the weapon was opened.</summary>
        private RecoilKick[] _start = Array.Empty<RecoilKick>();

        private string _startId;

        public HandlingTab(WeaponCreatorWindow window)
            : base(window)
        {
        }

        protected override void Build()
        {
            var page = Scroll();
            if (Weapon.IsMelee)
            {
                page.Add(Swing());
                page.Add(Hands());
                page.Add(Feel());
                return;
            }

            page.Add(Ammo());
            page.Add(Hands());
            page.Add(Recoil());
            page.Add(Accuracy());
            page.Add(Feel());
        }

        private VisualElement Swing()
        {
            var box = ToolUi.Section("The swing");
            box.Add(Seconds("Before it hits", () => Weapon.WindupMs, ms => Weapon.WindupMs = ms, "From the click until the weapon comes down."));
            box.Add(Number("Time in which it hits", "s", 0.034f, 8.5f, () => Weapon.ActiveMs / 1000f, s => Weapon.ActiveMs = Mathf.RoundToInt(s * 1000f)));
            box.Add(Seconds("After the hit", () => Weapon.RecoveryMs, ms => Weapon.RecoveryMs = ms, "The next swing can start after this, but never faster than the swings per minute below."));
            box.Add(Whole("Most swings per minute", string.Empty, 1, FireTiming.MaxRpm, () => Weapon.Rpm, n => Weapon.Rpm = n,
                "It never swings faster than this, however short the times above are."));
            box.Add(Number("Reach", "m", 0.1f, 10f, () => Weapon.ReachCm / 100f, m => WeaponEdits.SetReach(Weapon, Mathf.RoundToInt(m * 100f)),
                "How far away it hits, from the eyes."));
            box.Add(Number("Width of the swing", "m", 0f, 2f, () => Weapon.SweepRadiusCm / 100f, m => Weapon.SweepRadiusCm = Mathf.RoundToInt(m * 100f),
                "Wider = easier to hit."));
            return box;
        }

        private VisualElement Hands()
        {
            var box = ToolUi.Section("Changing weapons");
            box.Add(Seconds("Draw it", () => Weapon.EquipMs, ms => Weapon.EquipMs = ms));
            box.Add(Seconds("Put it away", () => Weapon.HolsterMs, ms => Weapon.HolsterMs = ms));
            return box;
        }

        private VisualElement Ammo()
        {
            var box = ToolUi.Section("Ammo and reload");
            var ammo = Window.Catalog.Ammo.Where(a => a != null).ToList();
            box.Add(Choice("Ammo", ammo, AmmoCreation.Name, () => Window.Catalog.FindAmmo(Weapon.AmmoId),
                a => AmmoCreation.SetAmmo(Window.Catalog, Weapon, a)));
            box.Add(ToolUi.Row(ToolUi.Button("Kinds of ammo...", () => AmmoWindow.Open(Weapon.AmmoId), "Change what the ammo does, or make a new kind.")));
            box.Add(Whole("Magazine", "rounds", 1, WeaponDefinition.MaxMagazine, () => Weapon.MagazineSize, n => Weapon.MagazineSize = n,
                "If you make it smaller, rounds that no longer fit are lost from guns players already have."));
            box.Add(Check("Round by round", () => Weapon.PerShellReload, on => WeaponEdits.SetPerRound(Weapon, on),
                "On = rounds go in one at a time, like a pump shotgun. Off = a whole magazine."));

            var whole = new VisualElement();
            whole.Add(Seconds("Reload", () => Weapon.ReloadTacticalMs, ms => Weapon.ReloadTacticalMs = ms, "With rounds left in the gun."));
            whole.Add(Seconds("Reload when empty", () => Weapon.ReloadEmptyMs, ms => Weapon.ReloadEmptyMs = ms));
            ShowIf(whole, () => !Weapon.PerShellReload);
            box.Add(whole);

            var rounds = new VisualElement();
            rounds.Add(Seconds("Start", () => Weapon.ReloadStartMs, ms => Weapon.ReloadStartMs = ms));
            rounds.Add(Seconds("Each round", () => Weapon.ReloadPerRoundMs, ms => Weapon.ReloadPerRoundMs = ms));
            rounds.Add(Seconds("End", () => Weapon.ReloadEndMs, ms => Weapon.ReloadEndMs = ms));
            ShowIf(rounds, () => Weapon.PerShellReload);
            box.Add(rounds);
            return box;
        }

        private VisualElement Recoil()
        {
            var box = ToolUi.Section("Recoil", "How the aim jumps up while shooting. Single kicks can be changed under \"All values\".");
            if (_startId != Weapon.Id)
            {
                _startId = Weapon.Id;
                _start = Pattern();
            }

            var values = new VisualElement();
            values.style.flexGrow = 1;
            values.Add(Slide("Strength", "%", WeakestPercent, StrongestPercent, StrengthPercent,
                percent => Weapon.RecoilPattern = WeaponEdits.ScaleRecoil(_start, Mathf.RoundToInt(percent)), "100 % = as it was when you opened the weapon."));
            values.Add(Number("While aiming", "%", 0f, 200f, () => Weapon.AdsRecoilPermille / 10f, p => Weapon.AdsRecoilPermille = Mathf.RoundToInt(p * 10f),
                "Of the recoil from the hip."));
            var drawing = new RecoilDrawing();
            drawing.style.marginLeft = 16;
            OnShow(() => drawing.Show(new WeaponNumbers(Window.Catalog, Weapon).Recoil(Mathf.Min(MostShotsDrawn, Weapon.MagazineSize), aiming: false)));
            var row = ToolUi.Row(values, drawing);
            row.style.alignItems = Align.FlexStart;
            box.Add(row);
            box.Add(ToolUi.Note("The picture shows where the shots go from the hip when the button is held and the mouse stands still. 1 is the first shot."));
            return box;
        }

        private RecoilKick[] Pattern() => (RecoilKick[])(Weapon.RecoilPattern ?? Array.Empty<RecoilKick>()).Clone();

        private float StrengthPercent()
        {
            var percent = WeaponEdits.RecoilPercent(_start, Pattern(), StrongestPercent);
            if (percent < 0)
            {
                _start = Pattern(); // changed kick by kick: the new pattern is the 100 %
                percent = 100;
            }

            return percent;
        }

        private VisualElement Accuracy()
        {
            var box = ToolUi.Section("Accuracy", "0 degrees = every shot goes exactly to the crosshair. 1 degree = up to 17 cm beside it at 10 m.");
            box.Add(Degrees("From the hip", () => Weapon.SpreadHipMillideg, v => Weapon.SpreadHipMillideg = v));
            box.Add(Degrees("While aiming", () => Weapon.SpreadAdsMillideg, v => Weapon.SpreadAdsMillideg = v));
            box.Add(Degrees("Added by moving", () => Weapon.SpreadMovingMillidegPerMps, v => Weapon.SpreadMovingMillidegPerMps = v,
                "For each metre per second. Running is 4.5 metres per second."));
            box.Add(Number("While crouching", "%", 0f, 200f, () => Weapon.CrouchSpreadPermille / 10f, p => Weapon.CrouchSpreadPermille = Mathf.RoundToInt(p * 10f),
                "Of the spread when standing. 70 % = steadier."));
            return box;
        }

        // ------------------------------------------------------------------ how it feels

        /// <summary>The picture only: no number in here moves a shot. They belong to the model, so a borrowed look is not changed here.</summary>
        private VisualElement Feel()
        {
            var box = ToolUi.Section("How it feels", "What the player sees: how it kicks in the hands, and where the camera stands. Nothing here changes where a shot goes.");
            var others = Window.Weapons.Where(w => w != Weapon && w.ModelId == Weapon.ModelId).Select(WeaponWords.Name).ToList();
            if (!WeaponFeels.HasOwn(Weapon))
            {
                box.Add(ToolUi.Note($"It looks like {others.FirstOrDefault() ?? "another weapon"}, so it also feels like it. Choose a model for it on the tab Model, then you can change this."));
                return box;
            }

            if (others.Count > 0)
            {
                box.Add(ToolUi.Note($"{string.Join(", ", others)} looks like this weapon, so this changes it too."));
            }

            Add("In the hands", WeaponFeels.InTheHands);
            if (!Weapon.IsMelee)
            {
                var falls = new Toggle();
                falls.RegisterValueChangedCallback(e => EditFeel("Change Magazine", (ref WeaponFeel f) => f.DropsMagazine = e.newValue));
                OnShow(() => falls.SetValueWithoutNotify(Mine().DropsMagazine));
                var field = ToolUi.Field("The empty magazine falls", falls, "When it is reloaded empty.");
                ShowIf(field, () => !Weapon.PerShellReload && WeaponFeels.HasAMagazineToDrop(WeaponVisualsGenerator.Ensure(), Weapon.ModelId));
                box.Add(field);
            }

            Add("The camera while aiming", WeaponFeels.WhileAiming);
            Add(Weapon.IsMelee ? "The camera when it hits" : "The camera at a shot", WeaponFeels.AtAShot);
            var starter = Window.Catalog.FindWeapon(WeaponFeels.StarterOf(Weapon));
            box.Add(ToolUi.Row(ToolUi.Button("Back to the first numbers", () => EditVisuals("Reset Feel", v => WeaponFeels.Reset(v, Weapon)),
                starter == Weapon ? "The numbers it came with." : $"The numbers {WeaponWords.Name(starter)} came with.")));
            return box;

            void Add(string title, WeaponFeels.Field[] fields)
            {
                var heading = new Label(title);
                heading.style.marginTop = 6;
                heading.style.unityFontStyleAndWeight = FontStyle.Bold;
                box.Add(heading);
                foreach (var field in fields.Where(f => !f.OnlyGuns || !Weapon.IsMelee))
                {
                    var slider = SlideField(field.Least, field.Most, () => field.Get(Mine()),
                        v => EditFeel("Change " + field.Name, (ref WeaponFeel f) => f = field.Set(f, v)));
                    box.Add(ToolUi.Field(field.Name, ToolUi.Row(slider, Unit(field.Unit)), field.Hint));
                }
            }
        }

        private WeaponFeel Mine() => WeaponFeels.Of(WeaponVisualsGenerator.Ensure(), Weapon.ModelId);

        private void EditFeel(string what, WeaponFeels.Edit edit) => EditVisuals(what, v => WeaponFeels.Change(v, Weapon.ModelId, edit));

        private void EditVisuals(string what, Action<WeaponVisualDefinition> edit)
        {
            var visuals = WeaponVisualsGenerator.Ensure();
            Undo.RecordObject(visuals, what);
            edit(visuals);
            EditorUtility.SetDirty(visuals);
            Window.Refresh();
        }

        private VisualElement Degrees(string name, Func<int> get, Action<int> set, string hint = null) =>
            Number(name, "degrees", 0f, 45f, () => get() / 1000f, v => set(Mathf.RoundToInt(v * 1000f)), hint);
    }
}
