using System;
using System.Collections.Generic;
using System.Linq;
using Game.Weapons;

namespace Game.DevTools.WeaponCreator
{
    /// <summary>Two or three weapons beside each other as a table, from the game's own rules (<see cref="WeaponNumbers"/>).</summary>
    public static class WeaponComparison
    {
        /// <summary>More curves in one chart cannot be told apart.</summary>
        public const int Most = 3;

        private const int RecoilShots = 10;
        private static readonly int[] Metres = { 10, 30, 80 };

        public sealed class Row
        {
            public string Name, Help;
            public string[] Values;

            /// <summary>The best of the row; nobody is when all are the same or when more is neither better nor worse.</summary>
            public bool[] IsBest;
        }

        private enum Better
        {
            More,
            Less,
        }

        /// <param name="grams">What a weapon weighs.</param>
        public static List<Row> Rows(WeaponCatalog catalog, IReadOnlyList<WeaponDefinition> weapons, HitTarget target, Func<WeaponDefinition, int> grams)
        {
            var numbers = weapons.Select(w => new WeaponNumbers(catalog, w, target)).ToArray();
            var rows = new List<Row>();
            var melee = weapons[0].IsMelee;
            if (melee)
            {
                var close = numbers.Min(n => n.TypicalDistanceCm);
                Add("Damage of one hit", "Health points.", n => numbers[n].Damage(close), v => $"{v:0.#}", Better.More);
                Add("Swings to kill", null, n => Count(numbers[n].ShotsToKill(close)), v => $"{v:0}", Better.Less);
                Add("Time to kill", "From the first hit to the last.", n => Count(numbers[n].TimeToKillMs(close)) / 1000f, Seconds, Better.Less);
                Add("Reach", null, n => weapons[n].ReachCm / 100f, v => $"{v:0.##} m", Better.More);
            }
            else
            {
                foreach (var metres in Metres)
                {
                    var cm = metres * 100;
                    Add($"Damage at {metres} m", "Health points one shot takes. A shotgun counts with the pellets that usually hit.", n => numbers[n].Damage(cm),
                        v => $"{v:0.#}", Better.More);
                }

                foreach (var metres in Metres)
                {
                    var cm = metres * 100;
                    Add($"Shots to kill at {metres} m", null, n => Count(numbers[n].ShotsToKill(cm)), v => $"{v:0}", Better.Less);
                }

                foreach (var metres in Metres)
                {
                    var cm = metres * 100;
                    Add($"Time to kill at {metres} m", "Every shot hits, from the first to the last. Never = one magazine is not enough.",
                        n => Count(numbers[n].TimeToKillMs(cm)) / 1000f, Seconds, Better.Less);
                }
            }

            Add(melee ? "Swings per second" : "Shots per second", null, n => numbers[n].ShotsPerSecond, v => $"{v:0.#}", Better.More);
            if (!melee)
            {
                Add("Magazine", "Rounds.", n => weapons[n].MagazineSize, v => $"{v:0}", Better.More);
                Add("Reload", "From empty to full.", n => numbers[n].ReloadMs / 1000f, Seconds, Better.Less);
                Add($"Climbs in {RecoilShots} shots", "How far the aim jumps up from the hip when nobody pulls against it. A smaller magazine stops earlier.",
                    n => numbers[n].Recoil(Math.Min(RecoilShots, weapons[n].MagazineSize), aiming: false).Max(p => p.y), v => $"{v:0.#} degrees", Better.Less);
                Add("Good range", null, n => weapons[n].EffectiveRangeCm / 100f, v => $"{v:0} m", Better.More);
            }

            Add("Draw it", null, n => weapons[n].EquipMs / 1000f, Seconds, Better.Less);
            Add("Weight", null, n => grams(weapons[n]) / 1000f, v => $"{v:0.##} kg", Better.Less);
            Add("Noise for zombies", null, n => weapons[n].NoiseRadiusCm / 100f, v => $"{v:0} m", Better.Less);
            return rows;

            void Add(string name, string help, Func<int, float> value, Func<float, string> say, Better better)
            {
                var values = Enumerable.Range(0, weapons.Count).Select(value).ToArray();
                var known = values.Where(v => !float.IsNaN(v)).ToArray();
                var best = known.Length == 0 ? float.NaN : better == Better.More ? known.Max() : known.Min();
                var differ = values.Select(v => float.IsNaN(v) ? "never" : say(v)).Distinct().Count() > 1;
                rows.Add(new Row
                {
                    Name = name,
                    Help = help,
                    Values = values.Select(v => float.IsNaN(v) ? "never" : say(v)).ToArray(),
                    IsBest = values.Select(v => differ && !float.IsNaN(v) && say(v) == say(best)).ToArray(),
                });
            }
        }

        private static float Count(int number) => number == WeaponNumbers.Never ? float.NaN : number;

        private static string Seconds(float s) => $"{s:0.##} s";
    }
}
