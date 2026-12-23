using System;
using System.Collections.Generic;
using Game.Inventory;
using Game.Net.Combat;
using Game.Net.Server;
using Game.Survival;
using UnityEngine;

namespace Game.Net.FishNet.Survival.Tests
{
    /// <summary>
    /// The server's survival service with the real damage service and player directory, ticked like the session does:
    /// the flush (which tells the service), then the service's tick.
    /// </summary>
    internal sealed class SurvivalWorld : IDamageOutput
    {
        public const int MaxHealth = 10000;

        public readonly DamageService Damage = new DamageService();
        public readonly PlayerDirectory Players = new PlayerDirectory();
        public readonly FixedChance Chance = new FixedChance { Value = 999 };
        public readonly List<SurvivalBody> Bodies = new List<SurvivalBody>();
        public readonly List<(int Client, SurvivalStatus Status)> Sent = new List<(int, SurvivalStatus)>();
        public readonly List<DamageEvent> Damaged = new List<DamageEvent>();
        public readonly List<DeathEvent> Deaths = new List<DeathEvent>();
        public readonly SurvivalService Service;
        public uint Tick = 100;

        public SurvivalWorld(SurvivalSettings settings = null)
        {
            Service = new SurvivalService(settings ?? SurvivalSettings.Default, Damage, Players, Chance)
            {
                Send = (int client, in SurvivalStatus status) => Sent.Add((client, status)),
            };
        }

        /// <summary>A new character with a body; its health is full unless given.</summary>
        public Guid Join(int clientId, int entityId, int centiHp = 0)
        {
            var character = Guid.NewGuid();
            Players.Join(clientId, new PlayerIdentity(Guid.NewGuid(), character, "P" + clientId, default));
            Players.SetBody(entityId, clientId);
            Damage.Register(entityId, clientId, centiHp);
            Bodies.Add(new SurvivalBody { EntityId = entityId, Alive = true, Feet = new Vector3(entityId, 0f, 0f) });
            return character;
        }

        public SurvivalState State(Guid character)
        {
            if (!Service.TryGetState(character, out var state))
            {
                throw new InvalidOperationException("no entry");
            }

            return state;
        }

        /// <summary>A weapon's hit: <paramref name="centiHp"/> exactly, on the torso.</summary>
        public void Hit(int attackerId, int attackerClientId, int victimId, int centiHp, ShotKind kind = ShotKind.Bullet) =>
            Damage.OnHit(new ShotHit
            {
                AttackerId = attackerId, AttackerClientId = attackerClientId, VictimId = victimId, Region = HitboxRegion.Torso,
                Kind = kind, InputTick = Tick, ShotServerTick = Tick, WeaponIndex = 1, AmmoKey = -1,
            }, SurvivalService.Pure(centiHp));

        /// <summary>Ticks; <paramref name="body"/> changes every body before each tick (what the motors would say).</summary>
        public void Step(int ticks = 1, Func<SurvivalBody, SurvivalBody> body = null)
        {
            for (var i = 0; i < ticks; i++)
            {
                Tick++;
                Damage.Flush(Tick, this);
                for (var b = 0; b < Bodies.Count; b++)
                {
                    var next = Bodies[b];
                    next.Alive = Damage.IsAlive(next.EntityId);
                    next.Fired = next.Reloading = next.Switching = false;
                    Bodies[b] = body != null ? body(next) : next;
                }

                Service.Tick(Tick, Bodies);
            }
        }

        public void OnDamaged(in DamageEvent damage)
        {
            Damaged.Add(damage);
            Service.OnDamaged(damage);
        }

        public void OnDeath(in DeathEvent death)
        {
            Deaths.Add(death);
            Service.OnDied(death);
        }

        /// <summary>
        /// A use request in the tick about to run: the inventory's requests come before the survival tick of the same
        /// server tick.
        /// </summary>
        public InventoryReply Begin(int clientId, ItemSettings item, int catalogIndex, FakeUses uses, Guid itemId = default,
            bool alive = true) =>
            Service.Begin(new ItemUseStart(clientId, new FakePlayer { ClientId = clientId, IsAlive = alive }, Guid.Empty,
                itemId == Guid.Empty ? Guid.NewGuid() : itemId, 7, catalogIndex, item, Tick + 1, uses));

        public static ItemSettings Bandage => new ItemSettings
        {
            Id = "med.bandage", Category = ItemCategory.Medical, MaxStack = 5, Usable = true, UseTicks = 90, HealCentiHp = 500,
            StopsBleeding = true,
        };

        public static ItemSettings Beans => new ItemSettings
        {
            Id = "food.beans", Category = ItemCategory.Food, MaxStack = 4, Usable = true, UseTicks = 60, FoodPermille = 350,
        };
    }

    internal sealed class FixedChance : IChance
    {
        public int Value;

        public int NextPermille() => Value;
    }

    internal sealed class FakeUses : IItemUses
    {
        public bool Answer = true;
        public readonly List<(int Client, Guid Item, int Index)> Consumed = new List<(int, Guid, int)>();

        public bool ConsumeForUse(int clientId, Guid item, int catalogIndex)
        {
            Consumed.Add((clientId, item, catalogIndex));
            return Answer;
        }
    }

    internal sealed class FakePlayer : IInventoryPlayer
    {
        public int ClientId { get; set; }
        public bool IsAlive { get; set; }
        public Vector3 Feet => Vector3.zero;
        public Vector3 Eye => Vector3.up;
        public float Yaw => 0f;
        public int HealthCentiHp => 0;

        public void ReadWeapons(out WeaponState weapon, out WeaponLoadout loadout)
        {
            weapon = default;
            loadout = default;
        }

        public bool TryGetChangeTick(out uint tick)
        {
            tick = 0;
            return false;
        }

        public void SendLoadoutChange(byte[] change)
        {
        }

        public void SendMagazine(uint tick, int slot, in WeaponSlotLoadout entry)
        {
        }

        public void SetCarried(uint weapons)
        {
        }

        public void SetCarriedParts(ulong[] parts)
        {
        }

        public void SetWorn(uint worn)
        {
        }
    }
}
