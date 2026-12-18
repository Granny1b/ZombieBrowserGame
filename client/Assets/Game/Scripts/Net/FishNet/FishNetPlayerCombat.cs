using System.Collections.Generic;
using FishNet.Broadcast;
using FishNet.Connection;
using FishNet.Managing.Server;
using FishNet.Object;
using FishNet.Object.Synchronizing;
using FishNet.Transporting;
using Game.Net.Combat;
using UnityEngine;

namespace Game.Net.FishNet
{
    /// <summary>A kill feed line, server to clients per <see cref="KillFeedMode"/> (ADR 005 W10, "Other messages": about 8 B).</summary>
    public struct KillFeedBroadcast : IBroadcast
    {
        public ushort KillerClientId;
        public ushort VictimClientId;

        /// <summary>The weapon's catalog index; 255 = unknown.</summary>
        public byte WeaponIndex;

        public byte Region;
        public ushort DistanceDm;
    }

    /// <summary>
    /// A player's combat side on the wire (ADR 005 W9, W10, W12; the adapter end of <see cref="IDamageService"/>):
    /// the health as an owner-only <c>SyncVar&lt;ushort&gt;</c> of centi-HP (sent on change, never in the reconcile),
    /// <c>HitConfirm</c> to the shooter and <c>Damaged</c> to the victim (reliable TargetRpcs, about 6 and 3 B), and the
    /// server-side registration of the player with the damage service. The owning client raises
    /// <see cref="ClientCombatEvents"/> for the HUD. Server: <see cref="FishNetCombatOutput"/> calls it from the damage
    /// flush.
    /// <para>
    /// Death (ADR 005 W10, round 2 step 4): the server sets <see cref="IsDead"/> (an observers' <c>SyncVar&lt;bool&gt;</c>,
    /// so every client stops aiming at the body and draws the procedural fall) and tells the owner who killed it
    /// (<c>Died</c> TargetRpc, the death screen). <see cref="FishNetPredictedMotor"/> locks the input, stops the weapon
    /// step and the hitbox recording (it keeps reconciling the owner, so its body converges to the corpse);
    /// <see cref="FishNetPlayerSpawner"/> (subscribed to
    /// <see cref="ServerDied"/>) despawns the player after the death screen time and spawns a fresh one.
    /// </para>
    /// <para>
    /// The equipped weapon (ADR 005 W11) is an observers' <c>SyncVar&lt;byte&gt;</c> catalog index (255 = none), sent on
    /// change and to every new observer: remote shot effects and, from round 4, the weapon model use it.
    /// </para>
    /// </summary>
    public sealed class FishNetPlayerCombat : NetworkBehaviour
    {
        private static readonly Dictionary<int, FishNetPlayerCombat> SpawnedById = new Dictionary<int, FishNetPlayerCombat>();

        private readonly SyncVar<ushort> _health =
            new SyncVar<ushort>(new SyncTypeSettings(WritePermission.ServerOnly, ReadPermission.OwnerOnly));

        private readonly SyncVar<bool> _dead =
            new SyncVar<bool>(false, new SyncTypeSettings(WritePermission.ServerOnly, ReadPermission.Observers));

        /// <summary>No weapon in hand (<see cref="EquippedIndex"/>).</summary>
        public const byte NoWeapon = 255;

        private readonly SyncVar<byte> _equipped =
            new SyncVar<byte>(NoWeapon, new SyncTypeSettings(WritePermission.ServerOnly, ReadPermission.Observers));

        /// <summary>Server: a player died (raised in the damage flush, after the kill feed was sent).</summary>
        public static event System.Action<FishNetPlayerCombat, DeathEvent> ServerDied;

        /// <summary>
        /// Server: every damage event of the flush, after the victim's health was set (ADR 023 S6: bleeding starts from the
        /// damage that landed). Comes before the death of the same event. A subscriber that throws costs the later subscribers that event, never the flush.
        /// </summary>
        public static event System.Action<DamageEvent> ServerDamaged;

        /// <summary>Health, centi-HP: the server's value on the server, the SyncVar's on the owner (0 elsewhere).</summary>
        public int HealthCentiHp => _health.Value;

        /// <summary>Server, before the spawn: the health of a player that comes back, centi-HP. 0 = full.</summary>
        public int ServerStartHealth { private get; set; }

        /// <summary>Server: the damage service killed this player (it stays dead until it despawns).</summary>
        public bool ServerDead { get; private set; }

        /// <summary>Server: the server tick of the damage flush that killed it (valid while <see cref="ServerDead"/>).</summary>
        public uint ServerDeathTick { get; private set; }

        /// <summary>
        /// Dead: the server's own flag on the server (a host included), the observers' SyncVar on clients. A dead player is
        /// input-locked, never aimed at or claimed hit, and drawn fallen until it despawns.
        /// </summary>
        public bool IsDead => IsServerStarted ? ServerDead : _dead.Value;

        /// <summary>The catalog index of the weapon in hand (<see cref="NoWeapon"/> = none), as the server last set it.</summary>
        public int EquippedIndex => _equipped.Value == NoWeapon ? -1 : _equipped.Value;

        /// <summary>Client: when the dead flag arrived (Time.time), for the procedural fall; -1 while alive.</summary>
        public float DiedAtTime { get; private set; } = -1f;

        public static bool TryGet(int objectId, out FishNetPlayerCombat combat) =>
            SpawnedById.TryGetValue(objectId, out combat) && combat != null;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            SpawnedById.Clear();
            ServerDied = null;
            ServerDamaged = null;
        }

        private void Awake()
        {
            _health.OnChange += OnHealthChanged;
            _dead.OnChange += OnDeadChanged;
        }

        private void OnDestroy()
        {
            _health.OnChange -= OnHealthChanged;
            _dead.OnChange -= OnDeadChanged;
        }

        private void OnDeadChanged(bool previous, bool next, bool asServer)
        {
            if (next && !previous && DiedAtTime < 0f)
            {
                DiedAtTime = Time.time;
            }
        }

        /// <summary>Server: the weapon in hand changed (the motor after a step; <paramref name="weaponIndex"/> -1 = none).</summary>
        public void ServerSetEquipped(int weaponIndex)
        {
            var value = weaponIndex >= 0 && weaponIndex < NoWeapon ? (byte)weaponIndex : NoWeapon;
            if (_equipped.Value != value)
            {
                _equipped.Value = value;
            }
        }

        public override void OnStartNetwork() => SpawnedById[ObjectId] = this;

        public override void OnStopNetwork()
        {
            if (SpawnedById.TryGetValue(ObjectId, out var registered) && registered == this)
            {
                SpawnedById.Remove(ObjectId);
            }
        }

        public override void OnStartServer()
        {
            ServerDead = false;
            ServerDeathTick = 0;
            DiedAtTime = -1f;
            _dead.Value = false;
            // A fresh player (also a respawn, which is a new object): its shots count, whatever an earlier object with a
            // recycled id did.
            NetServices.HitValidation?.MarkAlive(ObjectId);
            var damage = NetServices.Damage;
            if (damage == null)
            {
                return;
            }

            damage.Register(ObjectId, Owner.IsValid ? Owner.ClientId : -1, ServerStartHealth);
            ServerStartHealth = 0;
            _health.Value = (ushort)Mathf.Clamp(damage.HealthCentiHp(ObjectId), 0, ushort.MaxValue);
        }

        public override void OnStopServer() => NetServices.Damage?.Remove(ObjectId);

        public override void OnStartClient()
        {
            if (_dead.Value && DiedAtTime < 0f)
            {
                DiedAtTime = Time.time; // spawned for this client while already dead: drawn fallen
            }

            if (IsOwner)
            {
                ClientCombatEvents.SetLocalClientId(Owner.ClientId);
                ClientCombatEvents.RaiseLocalHealth(_health.Value);
            }
        }

        private void OnHealthChanged(ushort previous, ushort next, bool asServer)
        {
            if (!asServer && IsOwner)
            {
                ClientCombatEvents.RaiseLocalHealth(next);
            }
        }

        /// <summary>
        /// Server: the damage flush applied <paramref name="damage"/> to this player. Bleeding and hunger
        /// (<see cref="ShotKind.Survival"/>) send no damage notice: the health bar and the bleeding mark show them (ADR 023 S5).
        /// </summary>
        internal void ServerHurt(in DamageEvent damage)
        {
            _health.Value = (ushort)Mathf.Clamp(damage.HealthAfterCentiHp, 0, ushort.MaxValue);
            if (Owner.IsValid && damage.Kind != ShotKind.Survival)
            {
                var yaw = KillFeed.YawTowards(transform.position, damage.Origin);
                DamagedTargetRpc(Owner, (ushort)Mathf.Clamp(damage.FinalCentiHp, 0, ushort.MaxValue),
                    (byte)(Mathf.RoundToInt(Mathf.Repeat(yaw, 360f) / 360f * 256f) & 0xFF));
            }
        }

        /// <summary>Server: it was healed and has this much now.</summary>
        internal void ServerHealed(int healthCentiHp) => _health.Value = (ushort)Mathf.Clamp(healthCentiHp, 0, ushort.MaxValue);

        /// <summary>Server: a shot of this player hit someone (<paramref name="damage"/>).</summary>
        internal void ServerHitConfirmed(in DamageEvent damage)
        {
            if (!Owner.IsValid)
            {
                return;
            }

            var regionAndKill = (byte)(((byte)damage.Region & 0x7F) | (damage.Killed ? 0x80 : 0));
            HitConfirmTargetRpc(Owner, (ushort)Mathf.Clamp(damage.VictimId, 0, ushort.MaxValue), regionAndKill,
                (ushort)Mathf.Clamp(damage.FinalCentiHp, 0, ushort.MaxValue));
        }

        /// <summary>Server: this player died in the damage flush.</summary>
        internal void ServerKilled(in DeathEvent death)
        {
            ServerDead = true;
            ServerDeathTick = death.ServerTick;
            DiedAtTime = Time.time;
            _health.Value = 0;
            _dead.Value = true;
            if (Owner.IsValid)
            {
                var rules = NetServices.Damage?.Rules ?? CombatRulesSettings.Default;
                var killer = death.KillerClientId == KillFeed.ZombieClientId || death.KillerClientId == KillFeed.WaterClientId ||
                             death.KillerClientId == KillFeed.HungerClientId
                    ? death.KillerClientId
                    : Mathf.Clamp(death.KillerClientId, -1, short.MaxValue);
                DiedTargetRpc(Owner, (short)killer,
                    (byte)(death.WeaponIndex >= 0 && death.WeaponIndex < 255 ? death.WeaponIndex : 255), (byte)death.Region,
                    KillFeed.DistanceDm(death.DistanceCm), (ushort)Mathf.Clamp(rules.DeathScreenMs, 0, ushort.MaxValue));
            }

            ServerDied?.Invoke(this, death);
        }

        /// <summary>Server: raises <see cref="ServerDamaged"/>; a subscriber's mistake does not stop the flush.</summary>
        internal static void RaiseServerDamaged(in DamageEvent damage)
        {
            try
            {
                ServerDamaged?.Invoke(damage);
            }
            catch (System.Exception wrong)
            {
                Debug.LogException(wrong);
            }
        }

        /// <summary>
        /// Server -> victim (ADR 005 W10): the death screen's line (killer, weapon, region, distance) and how long until the
        /// respawn. Sent in the flush that killed it; the kill feed may be off, this is not.
        /// </summary>
        [TargetRpc]
        private void DiedTargetRpc(NetworkConnection target, short killerClientId, byte weaponIndex, byte region,
            ushort distanceDm, ushort respawnMs)
        {
            var index = weaponIndex == 255 ? -1 : weaponIndex;
            var catalog = FishNetBootstrap.ActiveWeapons;
            var weapons = catalog != null ? catalog.Weapons : null;
            var id = weapons != null && index >= 0 && index < weapons.Length && weapons[index] != null ? weapons[index].Id : null;
            ClientCombatEvents.RaiseLocalDied(new LocalDeathInfo
            {
                KillerClientId = killerClientId,
                WeaponIndex = index,
                WeaponId = id,
                Region = (HitboxRegion)region,
                DistanceMetres = distanceDm / 10f,
                RespawnSeconds = respawnMs / 1000f,
            });
        }

        /// <summary>Server -> shooter (ADR 005 W12): a hit marker from the server's damage (head and kill variants).</summary>
        [TargetRpc]
        private void HitConfirmTargetRpc(NetworkConnection target, ushort victimId, byte regionAndKill, ushort damageCentiHp)
        {
            ClientCombatEvents.RaiseHitConfirmed(new HitConfirmInfo
            {
                TargetId = victimId,
                Region = (HitboxRegion)(regionAndKill & 0x7F),
                DamageCentiHp = damageCentiHp,
                Killed = (regionAndKill & 0x80) != 0,
            });
        }

        /// <summary>Server -> victim (ADR 005 W12): damage taken and where it came from (yaw in 256 steps).</summary>
        [TargetRpc]
        private void DamagedTargetRpc(NetworkConnection target, ushort amountCentiHp, byte fromYaw)
        {
            ClientCombatEvents.RaiseDamaged(new DamagedInfo { AmountCentiHp = amountCentiHp, FromYaw = fromYaw * (360f / 256f) });
        }
    }

    /// <summary>
    /// The FishNet side of the damage flush (<see cref="IDamageOutput"/>): health SyncVars, hit confirms, damage notices,
    /// the kill feed per <see cref="KillFeedMode"/> and the shooter's death for the hit validation
    /// (<see cref="IHitValidationService.MarkDead"/>, so its later requests are <see cref="FireVerdict.RejectedDead"/>).
    /// One instance per server; no allocation per event.
    /// </summary>
    public sealed class FishNetCombatOutput : IDamageOutput
    {
        private readonly ServerManager _server;

        public FishNetCombatOutput(ServerManager server) => _server = server;

        /// <summary>Deaths logged since start (one <c>[Combat]</c> line each; never per shot).</summary>
        public int Deaths { get; private set; }

        public void OnDamaged(in DamageEvent damage)
        {
            if (FishNetPlayerCombat.TryGet(damage.VictimId, out var victim))
            {
                victim.ServerHurt(damage);
            }

            // Bleeding and hunger mark nobody's hit (ADR 023 S5): the bleeding attacker may be far away by now.
            if (damage.Kind != ShotKind.Survival && FishNetPlayerCombat.TryGet(damage.AttackerId, out var attacker))
            {
                attacker.ServerHitConfirmed(damage);
            }

            FishNetPlayerCombat.RaiseServerDamaged(damage);
        }

        public void OnHealed(int entityId, int healthCentiHp)
        {
            if (FishNetPlayerCombat.TryGet(entityId, out var player))
            {
                player.ServerHealed(healthCentiHp);
            }
        }

        public void OnDeath(in DeathEvent death)
        {
            Deaths++;
            NetServices.HitValidation?.MarkDead(death.VictimId, death.ServerTick);
            var mode = NetServices.Damage?.Rules.KillFeedMode ?? KillFeedMode.Global;
            if (mode != KillFeedMode.Off && _server != null)
            {
                var wire = KillFeed.ToWire(death); // pure and tested (CombatServerTests)
                var message = new KillFeedBroadcast
                {
                    KillerClientId = wire.KillerClientId,
                    VictimClientId = wire.VictimClientId,
                    WeaponIndex = wire.WeaponIndex,
                    Region = wire.Region,
                    DistanceDm = wire.DistanceDm,
                };
                if (mode == KillFeedMode.Global)
                {
                    _server.Broadcast(message, requireAuthenticated: true, Channel.Reliable);
                }
                else
                {
                    foreach (var connection in _server.Clients.Values)
                    {
                        if (KillFeed.Sends(mode, connection.ClientId, death.KillerClientId, death.VictimClientId))
                        {
                            _server.Broadcast(connection, message, requireAuthenticated: true, Channel.Reliable);
                        }
                    }
                }
            }

            Debug.Log($"[Combat] obj {death.VictimId} (client {death.VictimClientId}) killed by obj {death.KillerId} " +
                      $"(client {death.KillerClientId}) weapon {death.WeaponIndex} {death.Region} at " +
                      $"{death.DistanceCm / 100f:0.0} m, tick {death.ServerTick}{(death.Trade ? " (trade)" : string.Empty)}");

            if (FishNetPlayerCombat.TryGet(death.VictimId, out var victim))
            {
                victim.ServerKilled(death);
            }
        }

        /// <summary>Client: a kill feed line arrived.</summary>
        public static void OnKillFeed(KillFeedBroadcast message, Channel channel) =>
            ClientCombatEvents.RaiseKillFeed(KillFeed.FromWire(new KillFeedWire
            {
                KillerClientId = message.KillerClientId,
                VictimClientId = message.VictimClientId,
                WeaponIndex = message.WeaponIndex,
                Region = message.Region,
                DistanceDm = message.DistanceDm,
            }));
    }
}
