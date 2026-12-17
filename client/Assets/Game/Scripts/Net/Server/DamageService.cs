using System.Collections.Generic;
using Game.Net.Combat;
using UnityEngine;

namespace Game.Net.Server
{
    /// <summary>
    /// Server-only health and damage (ADR 005 W9, W10), behind <see cref="IDamageService"/> and created by type name
    /// (<see cref="NetServices.Damage"/>), so client builds never contain it. Health is integer centi-HP per player
    /// (<see cref="CombatRulesSettings.MaxHealthCentiHp"/>, 100 HP = 10000), server-owned and never in the reconcile.
    /// <para>
    /// Every hit of a server tick (<see cref="OnHit"/>: bullets, pellets, projectile chords and melee sweeps, from
    /// <see cref="HitValidationService"/>) is priced at once (<see cref="DamageModel.HitCentiHp"/>: base x falloff on the
    /// hit's distance x the weapon's region multiplier x ammo x what the armor lets through) and batched; pellets of one shot on one
    /// victim merge into one entry. <see cref="Flush"/> (the adapter's post-tick) applies the batch sorted by attacker,
    /// input tick, victim and arrival, so the outcome does not depend on object or packet order: every victim alive when
    /// the flush starts takes every hit of the tick in that order until it dies (later hits on it are overkill, dropped);
    /// an attacker that dies in the same flush still deals its damage, so same-tick mutual kills both count (trades).
    /// Hits on a player that was dead before the flush are dropped (the shot's request may have waited; the shooter's own
    /// trades are decided by <see cref="FireVerdict.RejectedDead"/> keyed on its input tick). Each application is a
    /// <see cref="DamageEvent"/> and each death a <see cref="DeathEvent"/> through the adapter's
    /// <see cref="IDamageOutput"/> (health SyncVar, hit confirm, damage direction, kill feed, death handling).
    /// No allocation per hit or per tick: the batch and the death list are reused.
    /// </para>
    /// </summary>
    public sealed class DamageService : IDamageService
    {
        /// <summary>Hits one tick may batch (far above anything a 20-player match produces; more are dropped and counted).</summary>
        public const int MaxBatch = 4096;

        private struct PlayerHealth
        {
            public int ClientId;
            public int CentiHp;
            public bool Alive;
        }

        private struct Entry
        {
            public ShotHit Hit;
            public int RawCentiHp;
            public int FinalCentiHp;

            /// <summary>What the helmet stopped; the rest of the difference was the vest.</summary>
            public int HelmetCentiHp;

            public int Hits;
            public int Sequence;
        }

        private sealed class EntryOrder : IComparer<Entry>
        {
            public static readonly EntryOrder Instance = new EntryOrder();

            public int Compare(Entry a, Entry b)
            {
                var c = a.Hit.AttackerId.CompareTo(b.Hit.AttackerId);
                if (c != 0) return c;
                c = a.Hit.InputTick.CompareTo(b.Hit.InputTick);
                if (c != 0) return c;
                c = ((byte)a.Hit.Kind).CompareTo((byte)b.Hit.Kind);
                if (c != 0) return c;
                c = a.Hit.VictimId.CompareTo(b.Hit.VictimId);
                return c != 0 ? c : a.Sequence.CompareTo(b.Sequence);
            }
        }

        private readonly Dictionary<int, PlayerHealth> _players = new Dictionary<int, PlayerHealth>();
        private readonly List<Entry> _batch = new List<Entry>(64);
        private readonly List<DeathEvent> _deaths = new List<DeathEvent>(8);
        private readonly List<int> _healed = new List<int>(4); // told in the next flush
        private CombatRulesSettings _rules = CombatRulesSettings.Default;
        private DamageStats _stats;
        private int _sequence;

        public CombatRulesSettings Rules => _rules;

        public DamageStats Stats => _stats;

        public IArmorSource Armor { get; set; }

        public int Pending => _batch.Count;

        /// <summary>The health a player spawns with, centi-HP (the rules' value, within the 16-bit health SyncVar).</summary>
        public int MaxHealthCentiHp => Mathf.Clamp(_rules.MaxHealthCentiHp, 1, ushort.MaxValue);

        public void Configure(in CombatRulesSettings rules) => _rules = rules;

        public void Register(int entityId, int clientId, int centiHp = 0) =>
            _players[entityId] = new PlayerHealth
            {
                ClientId = clientId, CentiHp = centiHp > 0 ? System.Math.Min(centiHp, MaxHealthCentiHp) : MaxHealthCentiHp, Alive = true,
            };

        public void Remove(int entityId) => _players.Remove(entityId);

        public bool IsRegistered(int entityId) => _players.ContainsKey(entityId);

        public bool IsAlive(int entityId) => _players.TryGetValue(entityId, out var p) && p.Alive;

        public int HealthCentiHp(int entityId) => _players.TryGetValue(entityId, out var p) && p.Alive ? p.CentiHp : 0;

        public bool Heal(int entityId, int centiHp)
        {
            if (centiHp <= 0 || !_players.TryGetValue(entityId, out var player) || !player.Alive || player.CentiHp >= MaxHealthCentiHp)
            {
                return false;
            }

            player.CentiHp += System.Math.Min(centiHp, MaxHealthCentiHp - player.CentiHp);
            _players[entityId] = player;
            _healed.Add(entityId);
            return true;
        }

        public void Reset()
        {
            _players.Clear();
            _batch.Clear();
            _deaths.Clear();
            _healed.Clear();
            _stats = default;
            _sequence = 0;
        }

        /// <summary>The damage service needs only the hits; resolved requests are counted by the hit validation.</summary>
        public void OnShotResolved(in FireSubmission submission, in FireResult result)
        {
        }

        public void OnHit(in ShotHit hit, in WeaponSettings weapon)
        {
            _stats.Hits++;
            if (!DamageRules.Allows(hit))
            {
                _stats.Refused++;
                return;
            }

            var raw = DamageModel.HitCentiHp(weapon, hit.Region, hit.DistanceCm);
            var armor = Armor != null ? Armor.ArmorPermille(hit.VictimId, hit.Region) : 0;
            var final = armor > 0 ? DamageModel.HitCentiHp(weapon, hit.Region, hit.DistanceCm, armor) : raw;
            var helmet = hit.Region == HitboxRegion.Head ? raw - final : 0;
            if (final <= 0)
            {
                _stats.ZeroDamage++;
                return;
            }

            // Pellets of one shot arrive one after another: one entry per victim (summed, best region, nearest).
            if (hit.Kind == ShotKind.Pellets)
            {
                for (var j = _batch.Count - 1; j >= 0; j--)
                {
                    var previous = _batch[j];
                    if (previous.Hit.AttackerId != hit.AttackerId || previous.Hit.InputTick != hit.InputTick ||
                        previous.Hit.Kind != ShotKind.Pellets)
                    {
                        break; // the shot's own pellets are the newest entries
                    }

                    if (previous.Hit.VictimId != hit.VictimId)
                    {
                        continue;
                    }

                    previous.RawCentiHp += raw;
                    previous.FinalCentiHp += final;
                    previous.HelmetCentiHp += helmet;
                    previous.Hits++;
                    if (RegionRank(hit.Region) > RegionRank(previous.Hit.Region))
                    {
                        previous.Hit.Region = hit.Region;
                    }

                    if (hit.DistanceCm < previous.Hit.DistanceCm)
                    {
                        previous.Hit.DistanceCm = hit.DistanceCm;
                    }

                    _batch[j] = previous;
                    return;
                }
            }

            if (_batch.Count >= MaxBatch)
            {
                _stats.Overflow++;
                return;
            }

            _batch.Add(new Entry { Hit = hit, RawCentiHp = raw, FinalCentiHp = final, HelmetCentiHp = helmet, Hits = 1, Sequence = _sequence++ });
            if (_batch.Count > _stats.BatchMax)
            {
                _stats.BatchMax = _batch.Count;
            }
        }

        public void Flush(uint serverTick, IDamageOutput output)
        {
            for (var i = 0; i < _healed.Count; i++)
            {
                if (IsAlive(_healed[i]))
                {
                    output?.OnHealed(_healed[i], HealthCentiHp(_healed[i]));
                }
            }

            _healed.Clear();
            if (_batch.Count == 0)
            {
                return;
            }

            if (_batch.Count > 1)
            {
                _batch.Sort(EntryOrder.Instance);
            }

            _deaths.Clear();
            for (var i = 0; i < _batch.Count; i++)
            {
                var entry = _batch[i];
                ref readonly var hit = ref entry.Hit;
                if (!_players.TryGetValue(hit.VictimId, out var victim))
                {
                    _stats.HitsOnUnknown += entry.Hits;
                    continue;
                }

                if (!victim.Alive)
                {
                    _stats.HitsOnDead += entry.Hits; // dead before this flush, or killed earlier in it (overkill)
                    continue;
                }

                _stats.DamageCentiHp += Mathf.Min(entry.FinalCentiHp, victim.CentiHp); // a shot in the head deals more than there is
                victim.CentiHp = Mathf.Max(0, victim.CentiHp - entry.FinalCentiHp);
                var killed = victim.CentiHp == 0;
                victim.Alive = !killed;
                _players[hit.VictimId] = victim;
                _stats.Events++;
                if (entry.HelmetCentiHp > 0)
                {
                    Armor?.OnStopped(hit.VictimId, HitboxRegion.Head, entry.HelmetCentiHp);
                }

                var vest = entry.RawCentiHp - entry.FinalCentiHp - entry.HelmetCentiHp;
                if (vest > 0)
                {
                    Armor?.OnStopped(hit.VictimId, HitboxRegion.Torso, vest);
                }

                output?.OnDamaged(new DamageEvent
                {
                    AttackerId = hit.AttackerId,
                    AttackerClientId = hit.AttackerClientId,
                    VictimId = hit.VictimId,
                    VictimClientId = victim.ClientId,
                    WeaponIndex = hit.WeaponIndex,
                    AmmoKey = hit.AmmoKey,
                    Region = hit.Region,
                    DistanceCm = hit.DistanceCm,
                    RawCentiHp = entry.RawCentiHp,
                    FinalCentiHp = entry.FinalCentiHp,
                    HealthAfterCentiHp = victim.CentiHp,
                    Killed = killed,
                    Hits = entry.Hits,
                    Kind = hit.Kind,
                    ServerTick = serverTick,
                    Origin = hit.Origin,
                });

                if (killed)
                {
                    _stats.Deaths++;
                    _deaths.Add(new DeathEvent
                    {
                        VictimId = hit.VictimId,
                        VictimClientId = victim.ClientId,
                        KillerId = hit.AttackerId,
                        KillerClientId = hit.AttackerClientId,
                        WeaponIndex = hit.WeaponIndex,
                        Region = hit.Region,
                        DistanceCm = hit.DistanceCm,
                        ServerTick = serverTick,
                        Position = hit.VictimFeet,
                    });
                }
            }

            _batch.Clear();

            // Same-tick trades: a death whose killer died in this flush too (both deaths stand).
            for (var i = 0; i < _deaths.Count; i++)
            {
                var death = _deaths[i];
                for (var j = 0; j < _deaths.Count; j++)
                {
                    if (j != i && _deaths[j].VictimId == death.KillerId)
                    {
                        death.Trade = true;
                        _stats.TradeDeaths++;
                        break;
                    }
                }

                _deaths[i] = death;
            }

            for (var i = 0; i < _deaths.Count; i++)
            {
                output?.OnDeath(_deaths[i]);
            }

            _deaths.Clear();
        }

        /// <summary>Head over torso over legs (the region a merged pellet entry reports).</summary>
        private static int RegionRank(HitboxRegion region) => region switch
        {
            HitboxRegion.Head => 3,
            HitboxRegion.Torso => 2,
            HitboxRegion.Legs => 1,
            _ => 0,
        };
    }
}
