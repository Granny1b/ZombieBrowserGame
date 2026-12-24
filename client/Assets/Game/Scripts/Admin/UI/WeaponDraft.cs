using System.Collections.Generic;
using Game.Weapons;

namespace Game.Admin.UI
{
    /// <summary>
    /// The weapon numbers an admin has changed on the page and not sent yet, of all weapons together. It outlives the panel,
    /// the admin's death and a new connection. A number that is what the game plays already is no change and falls out.
    /// </summary>
    internal sealed class WeaponDraft
    {
        private readonly List<WeaponChange> _changes = new List<WeaponChange>();

        /// <summary>Counts up with every change.</summary>
        public int Version { get; private set; }

        /// <summary>In the order they were made.</summary>
        public IReadOnlyList<WeaponChange> Changes => _changes;

        public void Set(int weapon, WeaponNumber number, int value)
        {
            var at = _changes.FindIndex(c => c.Weapon == weapon && c.Number == number.Key);
            if (value == Running(weapon, number))
            {
                if (at >= 0)
                {
                    _changes.RemoveAt(at);
                    Version++;
                }

                return;
            }

            var change = new WeaponChange(weapon, number.Key, value);
            if (at < 0)
            {
                _changes.Add(change);
            }
            else if (_changes[at].Value != value)
            {
                _changes[at] = change;
            }
            else
            {
                return;
            }

            Version++;
        }

        public int CountOf(int weapon)
        {
            var count = 0;
            foreach (var change in _changes)
            {
                count += change.Weapon == weapon ? 1 : 0;
            }

            return count;
        }

        public int Weapons()
        {
            var weapons = new HashSet<int>();
            foreach (var change in _changes)
            {
                weapons.Add(change.Weapon);
            }

            return weapons.Count;
        }

        /// <summary>All but one number: what that one has to get along with.</summary>
        public List<WeaponChange> Without(int weapon, byte number) => _changes.FindAll(c => c.Weapon != weapon || c.Number != number);

        public void Forget(int weapon) => Drop(c => c.Weapon == weapon);

        public void Clear() => Drop(_ => true);

        /// <summary>These are published. What was typed after they were sent stays.</summary>
        public void Forget(IReadOnlyCollection<WeaponChange> sent) => Drop(c =>
        {
            foreach (var one in sent)
            {
                if (one.Weapon == c.Weapon && one.Number == c.Number && one.Value == c.Value)
                {
                    return true;
                }
            }

            return false;
        });

        /// <summary>The game plays other numbers than before.</summary>
        public void Tidy() => Drop(c => WeaponTuning.Find(c.Number) is not { } number || Running(c.Weapon, number) is not { } now || now == c.Value);

        private void Drop(System.Predicate<WeaponChange> which)
        {
            if (_changes.RemoveAll(which) > 0)
            {
                Version++;
            }
        }

        /// <returns>Null = there is no such weapon, or it does not have the number.</returns>
        private static int? Running(int weapon, WeaponNumber number)
        {
            var weapons = WeaponCatalog.Active != null ? WeaponCatalog.Active.Weapons : null;
            return weapons != null && weapon >= 0 && weapon < weapons.Length && weapons[weapon] != null && number.IsOn(weapons[weapon])
                ? number.Get(weapons[weapon])
                : (int?)null;
        }
    }
}
