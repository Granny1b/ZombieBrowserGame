using Game.DevTools.Editor;
using Game.Net.Combat;
using Game.Weapons;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.DevTools.WeaponCreator
{
    /// <summary>What a shot does, how fast they come and how far they work, with charts from the game's own models.</summary>
    internal sealed class DamageTab : WeaponTab
    {
        private const float MaxDamage = 10000f;

        /// <summary>The distances of the table below the charts, metres.</summary>
        private static readonly int[] TableMetres = { 1, 5, 10, 20, 30, 50, 80, 100, 150, 200, 300 };

        private DistanceChart _damage, _shots, _time;
        private VisualElement _falloff, _table;

        public DamageTab(WeaponCreatorWindow window)
            : base(window)
        {
        }

        protected override void Build()
        {
            var page = Scroll();
            page.Add(Damage());
            if (!Weapon.IsMelee)
            {
                page.Add(Fire());
                page.Add(Distance());
            }

            page.Add(Charts());
        }

        private VisualElement Damage()
        {
            var rules = Window.Catalog.BakeRules();
            var box = ToolUi.Section("Damage", $"A healthy player has {rules.MaxHealthCentiHp / 100f:0.#} health points.");
            box.Add(Number(Weapon.IsMelee ? "Damage per hit" : "Damage per bullet", "health points", 0.1f, MaxDamage, () => Weapon.DamageCentiHp / 100f,
                hp => Weapon.DamageCentiHp = Mathf.RoundToInt(hp * 100f), "Without armor, on the body."));
            if (!Weapon.IsMelee)
            {
                var pellets = Whole("Pellets per shot", string.Empty, 1, WeaponDefinition.MaxPellets, () => Weapon.PelletCount,
                    n => WeaponEdits.SetPellets(Weapon, n), "More than 1 for a shotgun. Each pellet does the damage above.");
                ShowIf(pellets, () => !Weapon.Projectile);
                box.Add(pellets);
            }

            if (rules.HeadshotsKill)
            {
                var head = new Label("A hit on a bare head always kills, whatever the damage is. This is a rule of the game for all weapons. " +
                                     "Only a zombie with a helmet survives it: the first shot takes the helmet, the next one kills.");
                head.style.whiteSpace = WhiteSpace.Normal;
                head.style.marginTop = 4;
                box.Add(head);
            }
            else
            {
                box.Add(Number("On the head", "%", 1f, 1000f, () => Weapon.HeadMultiplierPermille / 10f,
                    percent => Weapon.HeadMultiplierPermille = Mathf.RoundToInt(percent * 10f), "200 % = twice the damage."));
            }

            return box;
        }

        private VisualElement Fire()
        {
            var box = ToolUi.Section("How it fires", "Switch on what the weapon can do. Players change it with the key B.");
            foreach (var mode in new[] { FireMode.Semi, FireMode.Burst, FireMode.Auto })
            {
                box.Add(Check(WeaponWords.Mode(mode), () => Weapon.FireModes.Has(mode), on => WeaponEdits.SetMode(Weapon, mode, on), mode switch
                {
                    FireMode.Semi => "One shot for each click.",
                    FireMode.Burst => "A few quick shots for each click.",
                    _ => "Shoots as long as the button is held.",
                }));
            }

            // All three are listed; one the weapon cannot do is not taken.
            box.Add(Choice("It starts with", new[] { FireMode.Semi, FireMode.Burst, FireMode.Auto }, WeaponWords.Mode, () => Weapon.DefaultFireMode, mode =>
            {
                if (Weapon.FireModes.Has(mode))
                {
                    Weapon.DefaultFireMode = mode;
                }
            }));
            box.Add(Whole("Shots per minute", string.Empty, 1, FireTiming.MaxRpm, () => Weapon.Rpm, n => Weapon.Rpm = n,
                "600 = 10 shots per second."));

            var burst = new VisualElement();
            burst.Add(Whole("Shots in a burst", string.Empty, 2, WeaponDefinition.MaxBurstCount, () => Weapon.BurstCount, n => Weapon.BurstCount = n));
            burst.Add(Whole("Speed inside a burst", "shots per minute", 1, FireTiming.MaxRpm, () => Weapon.BurstRpm, n => Weapon.BurstRpm = n));
            burst.Add(Seconds("Pause after a burst", () => Weapon.BurstCooldownMs, ms => Weapon.BurstCooldownMs = ms));
            ShowIf(burst, () => Weapon.FireModes.Has(FireMode.Burst));
            box.Add(burst);
            return box;
        }

        private VisualElement Distance()
        {
            var box = ToolUi.Section("Distance");
            _falloff = new VisualElement();
            box.Add(_falloff);
            BuildFalloff();

            box.Add(Number("Good range", "m", 1f, 1000f, () => Weapon.EffectiveRangeCm / 100f,
                m => Weapon.EffectiveRangeCm = Mathf.Min(Mathf.RoundToInt(m * 100f), Weapon.MaxRangeCm),
                "Up to here one magazine must be enough to kill. The dashed line in the charts."));
            box.Add(Number("Longest range", "m", 1f, 1000f, () => Weapon.MaxRangeCm / 100f,
                m => WeaponEdits.SetMaxRange(Weapon, Mathf.RoundToInt(m * 100f)), "Beyond this a bullet does nothing."));

            var flies = Check("The bullet flies", () => Weapon.Projectile, on => WeaponEdits.SetProjectile(Weapon, on),
                "Off = it hits at once. On = it needs time to arrive, so one must aim ahead of somebody who runs.");
            ShowIf(flies, () => Weapon.PelletCount == 1 || Weapon.Projectile);
            box.Add(flies);
            var speed = Number("Speed of the bullet", "m per second", 10f, 20000f, () => Weapon.MuzzleVelocityCmPerS / 100f,
                v => Weapon.MuzzleVelocityCmPerS = Mathf.RoundToInt(v * 100f), "A bullet flies for at most 1 second.");
            ShowIf(speed, () => Weapon.Projectile);
            box.Add(speed);
            return box;
        }

        /// <summary>Three simple numbers for the usual two distances, a list for a weapon with more or fewer.</summary>
        private void BuildFalloff()
        {
            _falloff.Clear();
            if (WeaponEdits.HasSimpleFalloff(Weapon))
            {
                _falloff.Add(Number("Full damage up to", "m", 0f, 999f, () => Simple(0).DistanceCm / 100f,
                    m => WeaponEdits.SetFalloff(Weapon, Mathf.RoundToInt(m * 100f), Simple(1).MultiplierPermille, Simple(1).DistanceCm)));
                _falloff.Add(Number("Then it falls to", "%", 0.1f, 100f, () => Simple(1).MultiplierPermille / 10f,
                    p => WeaponEdits.SetFalloff(Weapon, Simple(0).DistanceCm, Mathf.RoundToInt(p * 10f), Simple(1).DistanceCm)));
                _falloff.Add(Number("at", "m", 1f, 1000f, () => Simple(1).DistanceCm / 100f,
                    m => WeaponEdits.SetFalloff(Weapon, Simple(0).DistanceCm, Simple(1).MultiplierPermille, Mathf.RoundToInt(m * 100f)),
                    "It stays the same after that."));
                return;
            }

            var count = Weapon.Falloff?.Length ?? 0;
            _falloff.Add(ToolUi.Note(count == 0 ? "The damage is the same at every distance." : "The damage at each distance. In between it changes evenly."));
            for (var i = 0; i < count; i++)
            {
                var index = i;
                var metres = NumberField(0f, 1000f, () => Key(index).DistanceCm / 100f,
                    m => SetKey(index, new FalloffKey(Mathf.RoundToInt(m * 100f), Key(index).MultiplierPermille)));
                var percent = NumberField(0.1f, 100f, () => Key(index).MultiplierPermille / 10f,
                    p => SetKey(index, new FalloffKey(Key(index).DistanceCm, Mathf.RoundToInt(p * 10f))));
                _falloff.Add(ToolUi.Row(new Label("At"), metres, Unit("m:  "), percent, Unit("%  "),
                    ToolUi.Button("Remove", () => ChangeKeys("Remove Distance", () => WeaponEdits.RemoveFalloff(Weapon, index)))));
            }

            _falloff.Add(ToolUi.Row(ToolUi.Button("Add a distance", () => ChangeKeys("Add Distance", () => WeaponEdits.AddFalloff(Weapon)))));
        }

        // A field can outlive its line for the moment in which an Undo takes the line away.
        private FalloffKey Key(int index) => Weapon.Falloff != null && index < Weapon.Falloff.Length ? Weapon.Falloff[index] : new FalloffKey(0, 1000);

        private FalloffKey Simple(int index) => Key(index);

        private void SetKey(int index, FalloffKey key) => Window.Change("Change Damage At Distance", () =>
        {
            var keys = (FalloffKey[])Weapon.Falloff.Clone();
            keys[index] = key;
            Weapon.Falloff = keys;
        });

        private void ChangeKeys(string what, System.Action edit)
        {
            Window.Change(what, edit);
            Window.Reload(); // another number of lines
        }

        // ------------------------------------------------------------------ charts

        private VisualElement Charts()
        {
            var box = ToolUi.Section("What it does at a distance", "Hits on the body of a healthy player without armor, from the game's own rules." +
                (Weapon.PelletCount > 1 ? " A shotgun counts with the pellets that usually hit." : string.Empty));
            _damage = new DistanceChart("Damage of one shot", v => $"{v:0.#} health points", "too far", 10f);
            _shots = new DistanceChart(Weapon.IsMelee ? "Swings to kill" : "Shots to kill", v => $"{v:0}", "too far", 4f);
            _time = new DistanceChart("Time to kill (seconds)", v => $"{v:0.##} s", "not with one magazine", 0.5f);
            if (!Weapon.IsMelee)
            {
                var charts = new VisualElement();
                charts.style.flexDirection = FlexDirection.Row;
                charts.style.flexWrap = Wrap.Wrap;
                charts.Add(_damage);
                charts.Add(_shots);
                charts.Add(_time);
                box.Add(charts);
            }

            _table = new VisualElement();
            box.Add(_table);
            OnShow(ShowCharts);
            return box;
        }

        private void ShowCharts()
        {
            var mine = new WeaponNumbers(Window.Catalog, Weapon);
            var comparison = Window.Comparison;
            var other = comparison != null ? new WeaponNumbers(Window.Catalog, comparison) : null;
            if (!Weapon.IsMelee)
            {
                var range = WeaponNumbers.ChartRangeCm(Weapon);
                var name = WeaponWords.Name(Weapon);
                var otherName = WeaponWords.Name(comparison);
                var mark = Weapon.EffectiveRangeCm;
                _damage.Show(range, name, mine.Damage, otherName, other != null ? other.Damage : (System.Func<int, float>)null, mark);
                _shots.Show(range, name, cm => Value(mine.ShotsToKill(cm)), otherName,
                    other != null ? cm => Value(other.ShotsToKill(cm)) : (System.Func<int, float>)null, mark);
                _time.Show(range, name, cm => Value(mine.TimeToKillMs(cm)) / 1000f, otherName,
                    other != null ? cm => Value(other.TimeToKillMs(cm)) / 1000f : (System.Func<int, float>)null, mark);
            }

            ShowTable(mine);
        }

        private static float Value(int number) => number == WeaponNumbers.Never ? float.NaN : number;

        private void ShowTable(WeaponNumbers numbers)
        {
            _table.Clear();
            _table.Add(Line("Distance", "Damage", Weapon.IsMelee ? "Swings to kill" : "Shots to kill", "Time to kill", true));
            if (Weapon.IsMelee)
            {
                Add(numbers.TypicalDistanceCm);
                return;
            }

            foreach (var metres in TableMetres)
            {
                if (metres * 100 <= WeaponNumbers.ChartRangeCm(Weapon))
                {
                    Add(metres * 100);
                }
            }

            void Add(int cm)
            {
                var shots = numbers.ShotsToKill(cm);
                var time = numbers.TimeToKillMs(cm);
                var damage = numbers.Damage(cm);
                if (float.IsNaN(damage))
                {
                    _table.Add(Line(WeaponWords.Metres(cm), "too far", "never", "never", false)); // a flying bullet is gone before
                    return;
                }

                _table.Add(Line(WeaponWords.Metres(cm), damage.ToString("0.#"), shots == WeaponNumbers.Never ? "never" : shots.ToString(),
                    time == WeaponNumbers.Never ? "not with one magazine" : WeaponWords.Seconds(time), false));
            }
        }

        private static VisualElement Line(string distance, string damage, string shots, string time, bool isHeading)
        {
            var row = ToolUi.Row();
            foreach (var text in new[] { distance, damage, shots, time })
            {
                var cell = new Label(text);
                cell.style.width = 130;
                cell.style.color = isHeading ? new StyleColor(ToolUi.Muted) : new StyleColor(StyleKeyword.Null);
                row.Add(cell);
            }

            return row;
        }
    }
}
