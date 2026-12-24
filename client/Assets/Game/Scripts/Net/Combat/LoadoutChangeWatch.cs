using System;
using System.Text;

namespace Game.Net.Combat
{
    /// <summary>
    /// For bots only, a measurement (ADR 034): do loadout changes with parts come late more often than the others, for how long
    /// does the owner see the wrong weapon then, and does it end in the server's state? Totals of the process; what is under way
    /// belongs to one life.
    /// </summary>
    public sealed class LoadoutChangeWatch
    {
        public enum Kind
        {
            Parts,
            Weapons,
            Rounds,
        }

        public struct Totals
        {
            public int Changes, Late, LateTicks, LateTicksMax, WrongTicksMax, RightAgain, RightAgainTicksMax, Died;
        }

        private struct Waiting
        {
            public Kind Kind;
            public uint Tick, Arrived;
            public bool Replayed;
        }

        public static readonly Totals[] All = new Totals[3];

        /// <summary>The longest time the weapons and parts in the loadout differed from those in the item messages, in ticks.</summary>
        public static int DifferentTicksMax { get; private set; }

        private readonly System.Collections.Generic.List<Waiting> _waiting = new System.Collections.Generic.List<Waiting>();
        private uint _differentSince;

        /// <summary>Other parts on a weapon the player has: it comes from its own slot, as a new entry.</summary>
        public static Kind KindOf(LoadoutChange change)
        {
            foreach (var slot in change.Slots)
            {
                if (slot.From != LoadoutChange.NotFromSlot && slot.Entry.HasWeapon)
                {
                    return Kind.Parts;
                }
            }

            return change.Slots.Count > 0 ? Kind.Weapons : Kind.Rounds;
        }

        /// <param name="now">The newest tick the owner predicted.</param>
        public void Arrived(LoadoutChange change, bool late, uint now)
        {
            var kind = KindOf(change);
            ref var all = ref All[(int)kind];
            all.Changes++;
            if (!late)
            {
                return;
            }

            var ticks = (int)(now - change.Tick);
            all.Late++;
            all.LateTicks += ticks;
            all.LateTicksMax = Math.Max(all.LateTicksMax, ticks);
            _waiting.Add(new Waiting { Kind = kind, Tick = change.Tick, Arrived = now });
        }

        /// <summary>
        /// A reconcile, before the replays. The first one after the message puts the prediction right; the first one for a tick
        /// with the change shows whether it is: <paramref name="same"/> = slot and magazine were predicted as the server has them.
        /// </summary>
        public void Reconciled(uint tick, bool same, uint now)
        {
            for (var i = _waiting.Count - 1; i >= 0; i--)
            {
                var waiting = _waiting[i];
                ref var all = ref All[(int)waiting.Kind];
                if (!waiting.Replayed)
                {
                    waiting.Replayed = true;
                    all.WrongTicksMax = Math.Max(all.WrongTicksMax, (int)(now - waiting.Tick));
                    _waiting[i] = waiting;
                }
                else if (tick >= waiting.Tick && same)
                {
                    all.RightAgain++;
                    all.RightAgainTicksMax = Math.Max(all.RightAgainTicksMax, (int)(now - waiting.Arrived));
                    _waiting.RemoveAt(i);
                }
            }
        }

        /// <summary>The weapons and parts of the loadout beside those of the item messages, which come another way.</summary>
        public void Compared(bool same, uint now)
        {
            if (same)
            {
                _differentSince = 0u;
                return;
            }

            _differentSince = _differentSince == 0u ? now : _differentSince;
            DifferentTicksMax = Math.Max(DifferentTicksMax, (int)(now - _differentSince));
        }

        /// <summary>A new life. What a player still waited for when it died is counted apart.</summary>
        public void Reset()
        {
            foreach (var waiting in _waiting)
            {
                All[(int)waiting.Kind].Died++;
            }

            _waiting.Clear();
            _differentSince = 0u;
        }

        public static string Describe()
        {
            var text = new StringBuilder();
            for (var i = 0; i < All.Length; i++)
            {
                var t = All[i];
                text.Append($"{((Kind)i).ToString().ToLowerInvariant()} {t.Changes} (late {t.Late}, by {t.LateTicks} max {t.LateTicksMax}, wrong max {t.WrongTicksMax}, right again {t.RightAgain} max {t.RightAgainTicksMax}, died before {t.Died}), ");
            }

            return text.Append($"loadout differs from items max {DifferentTicksMax} ticks").ToString();
        }
    }
}
