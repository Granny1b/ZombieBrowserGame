using System;
using System.Collections.Generic;
using Game.Net;
using Game.Net.Combat;
using UnityEngine;

namespace Game.Zombies.Server
{
    /// <summary>What one shot did to one zombie, for the shooter's hit marker.</summary>
    internal struct ZombieShotResult
    {
        public int ClientId;
        public ZombieConfirm Confirm;
    }

    /// <summary>
    /// The damage rules of ADR 006 Z3 and ADR 015 (one shot per limb, helmet, vest). Hits of a tick are collected and applied in an order that does not depend on arrival,
    /// like the players' damage service does.
    /// </summary>
    internal sealed class ZombieDamage
    {
        private const int MaxBatch = 1024;

        private struct Entry
        {
            public ShotHit Hit;
            public int DamageCentiHp;
            public int Sequence;
        }

        private sealed class Order : IComparer<Entry>
        {
            public static readonly Order Instance = new Order();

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

        private readonly List<Entry> _batch = new List<Entry>(64);
        private int _sequence;

        // Of the shot being applied, per limb: hits strong enough, and the entry of the uppermost part they hit.
        private readonly int[] _limbHits = new int[ZombieAnatomy.Limbs];
        private readonly int[] _limbCut = new int[ZombieAnatomy.Limbs];
        private readonly int[] _limbFirst = new int[ZombieAnatomy.Limbs];

        public void Clear() => _batch.Clear();

        /// <param name="vestPermille">What the victim's vest takes off a hit on its torso.</param>
        public void Add(in ShotHit hit, in WeaponSettings weapon, int vestPermille = 0)
        {
            if (_batch.Count >= MaxBatch)
            {
                return;
            }

            // Limbs are priced like the torso; the weapon's leg multiplier is a rule for players. Only the torso wears the vest.
            var damage = DamageModel.HitCentiHp(weapon, hit.Region == HitboxRegion.Head ? HitboxRegion.Head : HitboxRegion.Torso,
                hit.DistanceCm, hit.Part == (byte)ZombiePart.Torso ? vestPermille : 0);
            _batch.Add(new Entry { Hit = hit, DamageCentiHp = damage, Sequence = _sequence++ });
        }

        public void Apply(ZombieInstance[] zombies, uint tick, List<ZombieEvent> events, List<ZombieShotResult> results,
            ref ZombieServerStats stats)
        {
            if (_batch.Count > 1)
            {
                _batch.Sort(Order.Instance);
            }

            // One shot at a time: the pellets of a blast on one zombie decide together (ADR 015).
            for (int from = 0, to; from < _batch.Count; from = to)
            {
                to = from + 1;
                while (to < _batch.Count && SameShot(_batch[from].Hit, _batch[to].Hit))
                {
                    to++;
                }

                var index = CrowdIds.ToIndex(_batch[from].Hit.VictimId);
                var zombie = (uint)index < (uint)zombies.Length && zombies[index].Alive ? zombies[index] : null;
                var blocked = zombie != null && StoppedByHelmet(zombie, from, to, tick, events, ref stats);
                var before = zombie?.Loss ?? LimbLoss.None;
                var cut = zombie != null ? CutLimbs(zombie, from, to, tick, events, ref stats) : 0;
                for (var i = from; i < to; i++)
                {
                    var entry = _batch[i];
                    if (zombie == null || !zombie.Alive || entry.DamageCentiHp <= 0 || entry.Hit.Part >= ZombieAnatomy.Count)
                    {
                        stats.HitsOnGone++;
                        continue;
                    }

                    if (blocked && entry.Hit.Part == (byte)ZombiePart.Head)
                    {
                        stats.Hits++;
                        Notice(zombie, entry.Hit, tick);
                        Confirm(results, entry.Hit, index, 0, false, true);
                        continue;
                    }

                    Apply(zombie, entry, before, ref cut, tick, events, results, ref stats);
                }
            }

            _batch.Clear();
        }

        private static bool SameShot(in ShotHit a, in ShotHit b) =>
            a.AttackerId == b.AttackerId && a.InputTick == b.InputTick && a.Kind == b.Kind && a.VictimId == b.VictimId;

        /// <summary>
        /// A shot that meets the helmet costs it one of its hits and does nothing to the head, with however many pellets: what
        /// takes the helmet off never kills through the head. The next shot finds a bare head.
        /// </summary>
        private bool StoppedByHelmet(ZombieInstance zombie, int from, int to, uint tick, List<ZombieEvent> events,
            ref ZombieServerStats stats)
        {
            if (zombie.Helmet <= 0)
            {
                return false;
            }

            for (var i = from; i < to; i++)
            {
                var entry = _batch[i];
                if (entry.DamageCentiHp <= 0 || entry.Hit.Part != (byte)ZombiePart.Head)
                {
                    continue;
                }

                var lost = --zombie.Helmet == 0;
                stats.HelmetHits++;
                var what = What(zombie, entry.Hit, lost ? ZombieEventKind.HelmetLost : ZombieEventKind.Hit, tick);
                if (lost)
                {
                    stats.HelmetsLost++;
                }
                else
                {
                    what.Data = 1;
                }

                events.Add(what);
                return true;
            }

            return false;
        }

        /// <summary>
        /// The limbs this shot takes at once (<see cref="ZombieSettings.OneShotSeversLimbs"/>): those with enough hits that
        /// are strong enough, at most <see cref="ZombieSettings.MaxLimbsPerShot"/>. The limb the centre pellet met comes
        /// first, so the limb somebody aims at goes even when others caught more. Then the most hit, and on a tie the one hit
        /// first. Each is cut at the uppermost part that was hit. Done before the damage, so the cuts are
        /// there even when the same shot kills.
        /// </summary>
        /// <returns>One bit per limb that was cut.</returns>
        private int CutLimbs(ZombieInstance zombie, int from, int to, uint tick, List<ZombieEvent> events, ref ZombieServerStats stats)
        {
            var settings = zombie.Settings;
            if (!settings.OneShotSeversLimbs)
            {
                return 0;
            }

            for (var limb = 0; limb < ZombieAnatomy.Limbs; limb++)
            {
                _limbHits[limb] = 0;
                _limbCut[limb] = -1;
            }

            for (var i = from; i < to; i++)
            {
                var entry = _batch[i];
                var part = (ZombiePart)entry.Hit.Part;
                var limb = ZombieAnatomy.Limb(part);
                if (limb < 0 || ZombieAnatomy.Missing(zombie.Loss, part) ||
                    (int)CombatUnits.MulPermille(entry.DamageCentiHp, settings.LimbPermille(entry.Hit.Kind)) < settings.SeverMinCentiHp)
                {
                    continue;
                }

                _limbHits[limb]++;
                if (_limbCut[limb] < 0)
                {
                    _limbCut[limb] = _limbFirst[limb] = i;
                }
                else if (entry.Hit.Part < _batch[_limbCut[limb]].Hit.Part)
                {
                    _limbCut[limb] = i;
                }
            }

            var needed = _batch[from].Hit.Kind == ShotKind.Pellets ? settings.PelletsToSeverLimb : 1;
            var cut = 0;
            for (var n = 0; n < settings.MaxLimbsPerShot; n++)
            {
                var best = -1;
                for (var limb = 0; limb < ZombieAnatomy.Limbs; limb++)
                {
                    if ((cut & 1 << limb) != 0 || _limbHits[limb] < Math.Max(1, needed))
                    {
                        continue;
                    }

                    if (_batch[_limbFirst[limb]].Hit.Pellet == 0)
                    {
                        best = limb;
                        break;
                    }

                    if (best < 0 || _limbHits[limb] > _limbHits[best] ||
                        _limbHits[limb] == _limbHits[best] && _limbFirst[limb] < _limbFirst[best])
                    {
                        best = limb;
                    }
                }

                if (best < 0)
                {
                    break;
                }

                cut |= 1 << best;
                var hit = _batch[_limbCut[best]].Hit;
                zombie.Loss = ZombieAnatomy.Sever(zombie.Loss, (ZombiePart)hit.Part);
                zombie.Attacking = false;
                stats.Severed++;
                events.Add(What(zombie, hit, ZombieEventKind.Sever, tick));
            }

            return cut;
        }

        /// <param name="before">What was missing before this shot: what the shot itself took counts as hit.</param>
        /// <param name="cut">The limbs this shot took so far, one bit each.</param>
        private static void Apply(ZombieInstance zombie, in Entry entry, LimbLoss before, ref int cut, uint tick,
            List<ZombieEvent> events, List<ZombieShotResult> results, ref ZombieServerStats stats)
        {
            var settings = zombie.Settings;
            var part = (ZombiePart)entry.Hit.Part;
            var dealt = entry.DamageCentiHp;
            var severed = false;
            // Taken by this very shot (CutLimbs): the hit counts in full, but the limb is off already.
            var planned = settings.OneShotSeversLimbs && !ZombieAnatomy.Missing(before, part) && ZombieAnatomy.Missing(zombie.Loss, part);
            var missing = !planned && ZombieAnatomy.Missing(zombie.Loss, part);
            var left = zombie.Health[(int)(missing ? ZombiePart.Torso : part)];
            if (part == ZombiePart.Torso)
            {
                Hurt(ref zombie.Health[(int)ZombiePart.Torso], dealt);
            }
            else if (part == ZombiePart.Head)
            {
                severed = Hurt(ref zombie.Health[(int)ZombiePart.Head], dealt);
            }
            else
            {
                dealt = (int)CombatUnits.MulPermille(dealt, settings.LimbPermille(entry.Hit.Kind));
                var body = (int)CombatUnits.MulPermille(dealt, settings.LimbBodySharePermille);
                if (missing)
                {
                    dealt = body; // the limb went between the shot and now: only the body feels it
                }
                else if (planned)
                {
                    Hurt(ref zombie.Health[(int)part], dealt);
                }
                else
                {
                    severed = Hurt(ref zombie.Health[(int)part], dealt);
                    if (severed && settings.OneShotSeversLimbs && !MayCut(ref cut, ZombieAnatomy.Limb(part), settings.MaxLimbsPerShot))
                    {
                        severed = false; // the shot took its share already: this limb hangs by a thread
                        zombie.Health[(int)part] = 1;
                    }
                }

                Hurt(ref zombie.Health[(int)ZombiePart.Torso], body);
            }

            stats.Hits++;
            stats.DamageCentiHp += Math.Min(dealt, left); // a shot in the head deals more than there is
            if (severed)
            {
                zombie.Loss = ZombieAnatomy.Sever(zombie.Loss, part);
                stats.Severed++;
            }

            var killed = ZombieAnatomy.Headless(zombie.Loss) || zombie.Health[(int)ZombiePart.Torso] <= 0;
            var what = What(zombie, entry.Hit, severed ? ZombieEventKind.Sever : ZombieEventKind.Hit, tick);

            // One burst per zombie, part and shooter in a tick: nine pellets are one wound.
            if (severed || !planned && !HasBurst(events, what))
            {
                events.Add(what);
            }

            if (killed)
            {
                stats.Deaths++;
                zombie.State = ZombieState.Dead;
                zombie.DeathTick = tick;
                zombie.Attacking = false;
                zombie.Target = -1;
                what.Kind = ZombieEventKind.Death;
                events.Add(what);
            }
            else
            {
                if (severed)
                {
                    zombie.Attacking = false; // losing a limb breaks off the attack, as the animation shows
                }

                Notice(zombie, entry.Hit, tick);
                if (!ZombieAnatomy.Crawling(before) && ZombieAnatomy.Crawling(zombie.Loss))
                {
                    zombie.BusyUntil = tick + (uint)CombatUnits.MsToTicks(settings.DropToCrawlMs);
                }
            }

            Confirm(results, entry.Hit, zombie.Index, dealt, killed, false);
        }

        private static bool MayCut(ref int cut, int limb, int max)
        {
            var bit = 1 << limb;
            if ((cut & bit) == 0)
            {
                var count = 0;
                for (var i = 0; i < ZombieAnatomy.Limbs; i++) count += cut >> i & 1;
                if (count >= max) return false;
            }

            cut |= bit;
            return true;
        }

        private static ZombieEvent What(ZombieInstance zombie, in ShotHit hit, ZombieEventKind kind, uint tick) => new ZombieEvent
        {
            Index = zombie.Index, Part = (ZombiePart)hit.Part, Direction = ZombieKey.PackYaw(YawTo(hit.Origin - hit.VictimFeet)),
            Tick = tick, ShooterClientId = hit.AttackerClientId, Kind = kind,
        };

        /// <summary>Whoever hurts it gets its attention, however far away.</summary>
        private static void Notice(ZombieInstance zombie, in ShotHit hit, uint tick)
        {
            if (hit.AttackerId != zombie.Target)
            {
                zombie.HitBy = hit.AttackerId;
            }

            ZombieBrain.Hear(zombie, hit.AttackerId, hit.Origin + Vector3.down * 1.5f, tick, true);
        }

        /// <summary>True when this took it to 0.</summary>
        private static bool Hurt(ref int health, int damage)
        {
            health = Math.Max(0, health - damage);
            return health == 0;
        }

        private static bool HasBurst(List<ZombieEvent> events, in ZombieEvent what)
        {
            for (var i = events.Count - 1; i >= 0; i--)
            {
                var e = events[i];
                if (e.Index == what.Index && e.Part == what.Part && e.ShooterClientId == what.ShooterClientId &&
                    e.Data == what.Data &&
                    (e.Kind == ZombieEventKind.Hit || e.Kind == ZombieEventKind.Sever))
                {
                    return true;
                }
            }

            return false;
        }

        private static void Confirm(List<ZombieShotResult> results, in ShotHit hit, int index, int dealt, bool killed,
            bool blocked)
        {
            if (hit.AttackerClientId < 0)
            {
                return;
            }

            // The head felt nothing: not a headshot, also when another pellet of the blast kills.
            var region = blocked ? HitboxRegion.Torso : hit.Region;
            for (var i = 0; i < results.Count; i++)
            {
                var r = results[i];
                if (r.ClientId != hit.AttackerClientId || r.Confirm.Index != index)
                {
                    continue;
                }

                r.Confirm.DamageCentiHp += dealt;
                r.Confirm.Killed |= killed;
                r.Confirm.Blocked |= blocked;
                if (region == HitboxRegion.Head) r.Confirm.Region = HitboxRegion.Head;
                results[i] = r;
                return;
            }

            results.Add(new ZombieShotResult
            {
                ClientId = hit.AttackerClientId,
                Confirm = new ZombieConfirm
                {
                    Index = index, Region = region, Killed = killed, Blocked = blocked, DamageCentiHp = dealt,
                },
            });
        }

        public static float YawTo(Vector3 way) => Mathf.Atan2(way.x, way.z) * Mathf.Rad2Deg;
    }
}
