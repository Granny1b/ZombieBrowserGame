using System;
using System.Collections.Generic;
using Game.Net.Combat;

namespace Game.Net
{
    /// <summary>Cumulative transport payload counters (bytes and messages handed to / received from the transport).</summary>
    public struct TrafficTotals
    {
        public long BytesIn;
        public long BytesOut;
        public long PacketsIn;
        public long PacketsOut;

        public void AddIn(int bytes)
        {
            BytesIn += bytes;
            PacketsIn++;
        }

        public void AddOut(int bytes)
        {
            BytesOut += bytes;
            PacketsOut++;
        }

        /// <summary>Per-second rates between two snapshots taken <paramref name="seconds"/> apart.</summary>
        public static NetTrafficRates Rate(in TrafficTotals from, in TrafficTotals to, float seconds)
        {
            if (seconds <= 0f)
            {
                return default;
            }

            return new NetTrafficRates
            {
                BytesInPerSecond = (to.BytesIn - from.BytesIn) / seconds,
                BytesOutPerSecond = (to.BytesOut - from.BytesOut) / seconds,
                PacketsInPerSecond = (to.PacketsIn - from.PacketsIn) / seconds,
                PacketsOutPerSecond = (to.PacketsOut - from.PacketsOut) / seconds,
            };
        }
    }

    public struct NetTrafficRates
    {
        public float BytesInPerSecond;
        public float BytesOutPerSecond;

        /// <summary>Transport messages per second; on a client roughly the snapshot rate it receives.</summary>
        public float PacketsInPerSecond;

        public float PacketsOutPerSecond;
    }

    /// <summary>Turns cumulative <see cref="TrafficTotals"/> into rates over fixed windows (1 s by default).</summary>
    public sealed class TrafficRateMeter
    {
        private TrafficTotals _windowStartTotals;
        private float _windowStartTime = -1f;

        /// <summary>Rates of the last completed window.</summary>
        public NetTrafficRates Rates { get; private set; }

        /// <param name="now">Seconds, any monotonic clock.</param>
        public void Update(in TrafficTotals totals, float now, float windowSeconds = 1f)
        {
            if (_windowStartTime < 0f)
            {
                Restart(totals, now);
                return;
            }

            var elapsed = now - _windowStartTime;
            if (elapsed >= windowSeconds)
            {
                Rates = TrafficTotals.Rate(_windowStartTotals, totals, elapsed);
                _windowStartTotals = totals;
                _windowStartTime = now;
            }
        }

        public void Restart(in TrafficTotals totals, float now)
        {
            _windowStartTotals = totals;
            _windowStartTime = now;
            Rates = default;
        }
    }

    /// <summary>
    /// How far the owner's predicted position jumped when the server state arrived (reconcile + replay), metres.
    /// Most reconciles agree to within millimetres; a <em>correction</em> is one above <see cref="CorrectionThreshold"/>.
    /// </summary>
    public sealed class PredictionErrorStats
    {
        public const float CorrectionThreshold = 0.01f;

        private double _sum;
        private double _correctionSum;

        public int Reconciles { get; private set; }
        public int Corrections { get; private set; }

        /// <summary>The owner's predicted weapon state against each reconcile, field by field (ADR 005 round 1).</summary>
        public WeaponPredictionStats Weapon { get; } = new WeaponPredictionStats();

        /// <summary>Error of the latest reconcile.</summary>
        public float Last { get; private set; }

        public float Max { get; private set; }

        /// <summary>Mean over all reconciles.</summary>
        public float Mean => Reconciles > 0 ? (float)(_sum / Reconciles) : 0f;

        /// <summary>Mean over corrections only (how big a visible snap is).</summary>
        public float MeanCorrection => Corrections > 0 ? (float)(_correctionSum / Corrections) : 0f;

        public void Report(float error)
        {
            Reconciles++;
            Last = error;
            _sum += error;
            Max = Math.Max(Max, error);
            if (error > CorrectionThreshold)
            {
                Corrections++;
                _correctionSum += error;
            }
        }

        public void Reset()
        {
            _sum = 0d;
            _correctionSum = 0d;
            Reconciles = 0;
            Corrections = 0;
            Last = 0f;
            Max = 0f;
            Weapon.Reset();
        }
    }

    /// <summary>
    /// ADR 005 round 1, the per-field weapon correction counter: for every reconcile of a tick the owner predicted, which
    /// fields of its predicted <see cref="WeaponState"/> differ from the server's (the gate of the spray test is zero
    /// for all of them), plus the inventory corrections (a server WeaponInventory value the owner had predicted
    /// differently). Owner only.
    /// </summary>
    public sealed class WeaponPredictionStats
    {
        /// <summary>Field names, in the order of <see cref="FieldCount"/> (JSON-safe).</summary>
        public static readonly string[] FieldNames =
        {
            "armed", "slot", "mode", "phase", "magazine", "seenTrigger", "seenReload", "phaseTicks", "credit", "spray",
            "recoverySub", "stage",
        };

        public const int FieldCount = 12;

        private readonly int[] _fields = new int[FieldCount];

        /// <summary>Reconciles compared (the owner had a prediction of that tick).</summary>
        public int Compared { get; private set; }

        /// <summary>Reconciles in which at least one weapon field differed.</summary>
        public int Mismatched { get; private set; }

        /// <summary>
        /// Of those, the ones while the player is dead: it predicted living ticks until it heard of its death, about a round
        /// trip per death (ADR 005 W10). The rest must be zero.
        /// </summary>
        public int MismatchedDead { get; private set; }

        /// <summary>WeaponInventory messages received, and how many corrected a predicted value.</summary>
        public int InventoryMessages { get; private set; }

        public int InventoryCorrections { get; private set; }

        /// <summary>Of those, the ones that arrived while the player is dead (see <see cref="MismatchedDead"/>).</summary>
        public int InventoryCorrectionsDead { get; private set; }

        /// <summary>
        /// Loadout changes received (ADR 007 I5), and how many came after their tick was predicted. <see cref="Compare"/> does
        /// not see a late one: the reconcile before it replays the tick with the change. But the player saw the wrong weapon
        /// for a moment, so the gate is zero here too.
        /// </summary>
        public int LoadoutChanges { get; private set; }

        public int LateLoadoutChanges { get; private set; }

        public void ReportLoadoutChange(bool late)
        {
            LoadoutChanges++;
            LateLoadoutChanges += late ? 1 : 0;
        }

        /// <summary>Mismatches of field <paramref name="index"/> (<see cref="FieldNames"/>).</summary>
        public int Field(int index) => index >= 0 && index < FieldCount ? _fields[index] : 0;

        /// <summary>The total over all fields.</summary>
        public int FieldMismatches
        {
            get
            {
                var total = 0;
                foreach (var count in _fields)
                {
                    total += count;
                }

                return total;
            }
        }

        public void Compare(bool predictedArmed, in WeaponState predicted, bool reconciledArmed, in WeaponState reconciled,
            bool dead = false)
        {
            Compared++;
            var before = FieldMismatches;
            Count(0, predictedArmed != reconciledArmed);
            if (predictedArmed && reconciledArmed)
            {
                Count(1, predicted.Slot != reconciled.Slot);
                Count(2, predicted.Mode != reconciled.Mode);
                Count(3, predicted.Phase != reconciled.Phase);
                Count(4, predicted.Magazine != reconciled.Magazine);
                Count(5, predicted.SeenTriggerSeq != reconciled.SeenTriggerSeq);
                Count(6, predicted.SeenReloadSeq != reconciled.SeenReloadSeq);
                Count(7, predicted.PhaseTicks != reconciled.PhaseTicks);
                Count(8, predicted.Credit != reconciled.Credit);
                Count(9, predicted.SprayIndex != reconciled.SprayIndex);
                Count(10, predicted.RecoverySub != reconciled.RecoverySub);
                Count(11, predicted.Stage != reconciled.Stage);
            }

            if (FieldMismatches != before)
            {
                Mismatched++;
                MismatchedDead += dead ? 1 : 0;
            }
        }

        public void ReportInventory(bool corrected, bool dead = false)
        {
            InventoryMessages++;
            if (corrected)
            {
                InventoryCorrections++;
                InventoryCorrectionsDead += dead ? 1 : 0;
            }
        }

        /// <summary>"0" when every field matched, else "name n, name n, ..." (for logs and the F3 overlay).</summary>
        public string Describe()
        {
            if (FieldMismatches == 0)
            {
                return "0";
            }

            var text = new System.Text.StringBuilder();
            for (var i = 0; i < FieldCount; i++)
            {
                if (_fields[i] > 0)
                {
                    text.Append(text.Length > 0 ? ", " : string.Empty).Append(FieldNames[i]).Append(' ').Append(_fields[i]);
                }
            }

            return text.ToString();
        }

        public void Reset()
        {
            Array.Clear(_fields, 0, _fields.Length);
            Compared = 0;
            Mismatched = 0;
            MismatchedDead = 0;
            InventoryMessages = 0;
            InventoryCorrections = 0;
            InventoryCorrectionsDead = 0;
            LoadoutChanges = 0;
            LateLoadoutChanges = 0;
        }

        private void Count(int index, bool differs)
        {
            if (differs)
            {
                _fields[index]++;
            }
        }
    }

    public struct DurationSummary
    {
        public int Count;
        public float P50;
        public float P99;
        public float Max;
        public float Mean;
    }

    /// <summary>Collects durations (e.g. server tick cost in ms) and summarises them with nearest-rank percentiles.</summary>
    public sealed class DurationSamples
    {
        private readonly List<float> _values = new List<float>(256);
        private float[] _sorted = new float[256];

        public int Count => _values.Count;

        public void Add(float value) => _values.Add(value);

        public void Clear() => _values.Clear();

        public DurationSummary Summarize()
        {
            var count = _values.Count;
            if (count == 0)
            {
                return default;
            }

            if (_sorted.Length < count)
            {
                _sorted = new float[Math.Max(count, _sorted.Length * 2)];
            }

            _values.CopyTo(_sorted);
            Array.Sort(_sorted, 0, count);
            var sum = 0d;
            for (var i = 0; i < count; i++)
            {
                sum += _sorted[i];
            }

            return new DurationSummary
            {
                Count = count,
                P50 = _sorted[Rank(0.50, count)],
                P99 = _sorted[Rank(0.99, count)],
                Max = _sorted[count - 1],
                Mean = (float)(sum / count),
            };
        }

        /// <summary>Nearest-rank index: the smallest value with at least <paramref name="p"/> of the samples at or below it.</summary>
        private static int Rank(double p, int count) => Math.Min(count - 1, Math.Max(0, (int)Math.Ceiling(p * count) - 1));
    }
}
