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
    /// The damage rules of ADR 006 Z3. Hits of a tick are collected and applied in an order that does not depend on arrival,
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

        public void Clear() => _batch.Clear();

        public void Add(in ShotHit hit, in WeaponSettings weapon)
        {
            if (_batch.Count >= MaxBatch)
            {
                return;
            }

            // Limbs are priced like the torso; the weapon's leg multiplier is a rule for players.
            var damage = DamageModel.HitCentiHp(weapon, hit.Region == HitboxRegion.Head ? HitboxRegion.Head : HitboxRegion.Torso,
                hit.DistanceCm);
            _batch.Add(new Entry { Hit = hit, DamageCentiHp = damage, Sequence = _sequence++ });
        }

        public void Apply(ZombieInstance[] zombies, uint tick, List<ZombieEvent> events, List<ZombieShotResult> results,
            ref ZombieServerStats stats)
        {
            if (_batch.Count > 1)
            {
                _batch.Sort(Order.Instance);
            }

            foreach (var entry in _batch)
            {
                var index = CrowdIds.ToIndex(entry.Hit.VictimId);
                if (entry.DamageCentiHp <= 0 || (uint)index >= (uint)zombies.Length || !zombies[index].Alive ||
                    entry.Hit.Part >= ZombieAnatomy.Count)
                {
                    stats.HitsOnGone++;
                    continue;
                }

                Apply(zombies[index], entry, tick, events, results, ref stats);
            }

            _batch.Clear();
        }

        private static void Apply(ZombieInstance zombie, in Entry entry, uint tick, List<ZombieEvent> events,
            List<ZombieShotResult> results, ref ZombieServerStats stats)
        {
            var settings = zombie.Settings;
            var part = (ZombiePart)entry.Hit.Part;
            var dealt = entry.DamageCentiHp;
            var severed = false;
            var left = zombie.Health[(int)(ZombieAnatomy.Missing(zombie.Loss, part) ? ZombiePart.Torso : part)];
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
                if (ZombieAnatomy.Missing(zombie.Loss, part))
                {
                    dealt = body; // the limb went between the shot and now: only the body feels it
                }
                else
                {
                    severed = Hurt(ref zombie.Health[(int)part], dealt);
                }

                Hurt(ref zombie.Health[(int)ZombiePart.Torso], body);
            }

            stats.Hits++;
            stats.DamageCentiHp += Math.Min(dealt, left); // a shot in the head deals more than there is
            var crawled = ZombieAnatomy.Crawling(zombie.Loss);
            if (severed)
            {
                zombie.Loss = ZombieAnatomy.Sever(zombie.Loss, part);
                stats.Severed++;
            }

            var killed = ZombieAnatomy.Headless(zombie.Loss) || zombie.Health[(int)ZombiePart.Torso] <= 0;
            var direction = ZombieKey.PackYaw(YawTo(entry.Hit.Origin - entry.Hit.VictimFeet));
            var what = new ZombieEvent
            {
                Index = zombie.Index, Part = part, Direction = direction, Tick = tick,
                ShooterClientId = entry.Hit.AttackerClientId, Kind = severed ? ZombieEventKind.Sever : ZombieEventKind.Hit,
            };

            // One burst per zombie, part and shooter in a tick: nine pellets are one wound.
            if (severed || !HasBurst(events, what))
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
            else if (severed)
            {
                zombie.Attacking = false; // losing a limb breaks off the attack, as the animation shows
            }

            if (!killed)
            {
                // Whoever hurts it gets its attention, however far away.
                ZombieBrain.Hear(zombie, entry.Hit.AttackerId, entry.Hit.Origin + Vector3.down * 1.5f, tick, true);
            }

            if (!killed && !crawled && ZombieAnatomy.Crawling(zombie.Loss))
            {
                zombie.BusyUntil = tick + (uint)CombatUnits.MsToTicks(settings.DropToCrawlMs);
            }

            Confirm(results, entry.Hit, zombie.Index, dealt, killed);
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
                    (e.Kind == ZombieEventKind.Hit || e.Kind == ZombieEventKind.Sever))
                {
                    return true;
                }
            }

            return false;
        }

        private static void Confirm(List<ZombieShotResult> results, in ShotHit hit, int index, int dealt, bool killed)
        {
            if (hit.AttackerClientId < 0)
            {
                return;
            }

            for (var i = 0; i < results.Count; i++)
            {
                var r = results[i];
                if (r.ClientId != hit.AttackerClientId || r.Confirm.Index != index)
                {
                    continue;
                }

                r.Confirm.DamageCentiHp += dealt;
                r.Confirm.Killed |= killed;
                if (hit.Region == HitboxRegion.Head) r.Confirm.Region = HitboxRegion.Head;
                results[i] = r;
                return;
            }

            results.Add(new ZombieShotResult
            {
                ClientId = hit.AttackerClientId,
                Confirm = new ZombieConfirm { Index = index, Region = hit.Region, Killed = killed, DamageCentiHp = dealt },
            });
        }

        public static float YawTo(Vector3 way) => Mathf.Atan2(way.x, way.z) * Mathf.Rad2Deg;
    }
}
