using System;
using System.Collections.Generic;
using System.Linq;
using Game.DevTools.Editor;
using Game.Inventory.Editor;
using Game.Weapons;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.DevTools.WeaponCreator
{
    /// <summary>The open weapon beside one or two others, against the body, a vest or the head: a table, the charts and the recoil.</summary>
    internal sealed class CompareTab : WeaponTab
    {
        private const int RecoilShots = 15;
        private const float NameWidth = 170f, CellWidth = 170f;

        private VisualElement _table, _recoil;
        private DistanceChart _damage, _shots, _time;

        /// <summary>Kept while the window is open, also for the next weapon.</summary>
        private string _target = HitTarget.Body.Name;

        public CompareTab(WeaponCreatorWindow window)
            : base(window)
        {
        }

        protected override void Build()
        {
            var page = Scroll();
            var who = ToolUi.Section("Compare " + WeaponWords.Name(Weapon));
            who.Add(ToolUi.Field("With", Chooser(() => Window.Comparison, w => Window.CompareWith(w))));
            who.Add(ToolUi.Field("And with", Chooser(() => Window.Second, w => Window.CompareAlso(w))));
            var targets = Targets();
            var target = Dropdown(targets, t => t.Name, t =>
            {
                _target = t.Name;
                Show();
            });
            OnShow(() => target.SetValueWithoutNotify(target.choices[Mathf.Max(0, targets.FindIndex(t => t.Name == _target))]));
            who.Add(ToolUi.Field("Where the shots hit", target, Window.Catalog.BakeRules().HeadshotsKill
                ? "A vest protects the body only. Any hit on the head kills, also through a helmet."
                : "A vest protects the body, a helmet the head."));
            page.Add(who);

            var table = ToolUi.Section("In numbers", "From the game's own rules, against a healthy player. The best in a line is bold.");
            _table = new VisualElement();
            table.Add(_table);
            page.Add(table);

            if (!Weapon.IsMelee)
            {
                (_damage, _shots, _time) = Charts();
                var charts = ToolUi.Section("Over the distance");
                var row = new VisualElement();
                row.style.flexDirection = FlexDirection.Row;
                row.style.flexWrap = Wrap.Wrap;
                row.Add(_damage);
                row.Add(_shots);
                row.Add(_time);
                charts.Add(row);
                page.Add(charts);

                var recoil = ToolUi.Section("Recoil", "Where the shots go from the hip when the button is held and the mouse stands still. All pictures have the same scale.");
                _recoil = new VisualElement();
                _recoil.style.flexDirection = FlexDirection.Row;
                _recoil.style.flexWrap = Wrap.Wrap;
                recoil.Add(_recoil);
                page.Add(recoil);
            }

            OnShow(ShowAll);
        }

        /// <summary>The three charts every page of the window uses.</summary>
        public static (DistanceChart Damage, DistanceChart Shots, DistanceChart Time) Charts() => (
            new DistanceChart("Damage of one shot", v => $"{v:0.#} health points", "too far", 10f),
            new DistanceChart("Shots to kill", v => $"{v:0}", "too far", 4f),
            new DistanceChart("Time to kill (seconds)", v => $"{v:0.##} s", "not with one magazine", 0.5f));

        public static void ShowCharts(IReadOnlyList<(string Name, WeaponNumbers Numbers)> weapons, int rangeCm, int markCm,
            DistanceChart damage, DistanceChart shots, DistanceChart time)
        {
            damage.Show(rangeCm, markCm, All(n => n.Damage));
            shots.Show(rangeCm, markCm, All(n => cm => Value(n.ShotsToKill(cm))));
            time.Show(rangeCm, markCm, All(n => cm => Value(n.TimeToKillMs(cm)) / 1000f));

            (string, Func<int, float>)[] All(Func<WeaponNumbers, Func<int, float>> value) => weapons.Select(w => (w.Name, value(w.Numbers))).ToArray();
        }

        private static float Value(int number) => number == WeaponNumbers.Never ? float.NaN : number;

        private List<HitTarget> Targets()
        {
            var items = ItemContentGenerator.LoadItems().Items;
            return HitTargets.All(items != null ? items.Items : Enumerable.Empty<Game.Inventory.ItemDefinition>(), Window.Catalog.BakeRules().HeadshotsKill);
        }

        private DropdownField Chooser(Func<WeaponDefinition> get, Action<WeaponDefinition> set)
        {
            var options = new List<WeaponDefinition> { null };
            options.AddRange(Window.Weapons.Where(w => w != Weapon && w.IsMelee == Weapon.IsMelee));
            return ChoiceField(options, w => w == null ? "nothing" : WeaponWords.Name(w), get, set);
        }

        private void ShowAll()
        {
            var weapons = new[] { Weapon, Window.Comparison, Window.Second }.Where(w => w != null).Distinct().ToList();
            var targets = Targets();
            var target = targets.FirstOrDefault(t => t.Name == _target);
            if (target.Name == null)
            {
                (target, _target) = (HitTarget.Body, HitTarget.Body.Name);
            }

            ShowTable(weapons, target);
            if (Weapon.IsMelee)
            {
                return;
            }

            var numbers = weapons.Select(w => (WeaponWords.Name(w), new WeaponNumbers(Window.Catalog, w, target))).ToList();
            ShowCharts(numbers, weapons.Max(WeaponNumbers.ChartRangeCm), 0, _damage, _shots, _time);

            _recoil.Clear();
            var points = weapons.Select((w, i) => numbers[i].Item2.Recoil(Mathf.Min(RecoilShots, w.MagazineSize), aiming: false)).ToList();
            var span = points.Max(RecoilDrawing.Span);
            for (var i = 0; i < weapons.Count; i++)
            {
                var drawing = new RecoilDrawing(ChartLook.Of(i));
                drawing.Show(points[i], span);
                var column = new VisualElement();
                column.style.marginRight = 16;
                column.style.width = 220;
                column.Add(ChartLook.Key(ChartLook.Of(i), WeaponWords.Name(weapons[i])));
                column.Add(drawing);
                _recoil.Add(column);
            }
        }

        private void ShowTable(IReadOnlyList<WeaponDefinition> weapons, HitTarget target)
        {
            _table.Clear();
            var head = ToolUi.Row(Cell(string.Empty, NameWidth));
            for (var i = 0; i < weapons.Count; i++)
            {
                var key = ChartLook.Key(ChartLook.Of(i), WeaponWords.Name(weapons[i]));
                key.style.width = CellWidth;
                head.Add(key);
            }

            _table.Add(head);
            var rows = WeaponComparison.Rows(Window.Catalog, weapons, target, w => WeaponItemSync.Find(w.Id)?.WeightGrams ?? 0);
            foreach (var row in rows)
            {
                var name = Cell(row.Name, NameWidth);
                name.style.color = ToolUi.Muted;
                var line = ToolUi.Row(name);
                line.tooltip = row.Help;
                line.style.height = 20;
                line.style.borderTopWidth = 1;
                line.style.borderTopColor = ToolUi.Line;
                line.style.width = NameWidth + CellWidth * weapons.Count;
                for (var i = 0; i < weapons.Count; i++)
                {
                    var cell = Cell(row.Values[i], CellWidth);
                    cell.style.unityFontStyleAndWeight = row.IsBest[i] ? FontStyle.Bold : FontStyle.Normal;
                    line.Add(cell);
                }

                _table.Add(line);
            }
        }

        private static Label Cell(string text, float width)
        {
            var cell = new Label(text);
            cell.style.width = width;
            return cell;
        }
    }
}
