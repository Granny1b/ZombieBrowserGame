using System;
using UnityEngine;

namespace Game.Net.Combat
{
    /// <summary>
    /// One hit the server decided (ADR 005 W7): a bullet, one pellet, a projectile chord or a melee sweep that reached a
    /// player's rewound hitbox. Handed to <see cref="IShotResultSink.OnHit"/> with the weapon's baked settings; the damage
    /// service turns it into centi-HP (falloff on <see cref="DistanceCm"/>, the region's multiplier, ammo, armor).
    /// </summary>
    public struct ShotHit
    {
        public int AttackerId;
        public int AttackerClientId;
        public int VictimId;
        public HitboxRegion Region;

        /// <summary>Crowd victims (ADR 006): the body part that was hit; 0 for players.</summary>
        public byte Part;

        /// <summary>Which ray of the shot: 0 = the only one, or a shotgun's centre pellet.</summary>
        public byte Pellet;

        /// <summary>From the shot's origin to the hit, centimetres (the travelled path for a projectile).</summary>
        public int DistanceCm;

        public ShotKind Kind;

        /// <summary>The shooter's input tick of the shot (pellets of one shot share it; the damage batch merges them).</summary>
        public uint InputTick;

        /// <summary>The server tick in which the shooter's input ran (the shot left the weapon).</summary>
        public uint ShotServerTick;

        public int WeaponIndex;
        public int AmmoKey;

        /// <summary>Where the shot started (the shooter's eye on the server): the victim's damage direction.</summary>
        public Vector3 Origin;

        /// <summary>The victim's feet in the rewound pose that was hit (the death position, ADR 005 W9).</summary>
        public Vector3 VictimFeet;
    }

    /// <summary>
    /// Where the server's shot results go (ADR 005 W7: replaces the discarded <c>out</c> result of the fire request, also
    /// for shots that waited for their input). Implemented by the server-only damage service; tests use fakes.
    /// </summary>
    public interface IShotResultSink
    {
        /// <summary>A request ended: evaluated (hits follow through <see cref="OnHit"/>), rejected or timed out.</summary>
        void OnShotResolved(in FireSubmission submission, in FireResult result);

        /// <summary>A hit; <paramref name="weapon"/> are the baked settings of the weapon that fired it.</summary>
        void OnHit(in ShotHit hit, in WeaponSettings weapon);
    }

    /// <summary>
    /// One application of damage (ADR 005 W9), raised in the per-tick flush for later subscribers (HUD feedback now; the
    /// Phase 5 <c>kills</c> table and Phase 7 bleeding later). Pellets of one shot on one victim are one event.
    /// </summary>
    public struct DamageEvent
    {
        public int AttackerId;
        public int AttackerClientId;
        public int VictimId;
        public int VictimClientId;
        public int WeaponIndex;
        public int AmmoKey;

        /// <summary>The best region of the hits merged into this event (head, then torso, then legs).</summary>
        public HitboxRegion Region;

        public int DistanceCm;

        /// <summary>Damage before armor, and after it (armor is 0 in Phase 3, so they are equal), centi-HP.</summary>
        public int RawCentiHp;

        public int FinalCentiHp;

        /// <summary>The victim's health after this event, centi-HP (0 = it died from this event).</summary>
        public int HealthAfterCentiHp;

        /// <summary>This event killed the victim.</summary>
        public bool Killed;

        /// <summary>Rays merged into this event (pellets of one shot; 1 otherwise).</summary>
        public int Hits;

        public ShotKind Kind;

        /// <summary>The server tick of the flush that applied it.</summary>
        public uint ServerTick;

        /// <summary>The shot's origin (the damage direction for the victim).</summary>
        public Vector3 Origin;
    }

    /// <summary>A player died (ADR 005 W9, W10): raised once, in the flush that took its health to 0.</summary>
    public struct DeathEvent
    {
        public int VictimId;
        public int VictimClientId;
        public int KillerId;
        public int KillerClientId;
        public int WeaponIndex;
        public HitboxRegion Region;
        public int DistanceCm;
        public uint ServerTick;

        /// <summary>The victim's feet in the pose the killing hit was judged against.</summary>
        public Vector3 Position;

        /// <summary>Its killer died in the same flush too (a same-tick trade).</summary>
        public bool Trade;
    }

    /// <summary>
    /// What the damage service's flush reports to the netcode adapter (health SyncVar, <c>HitConfirm</c> and
    /// <c>Damaged</c> TargetRpcs, the kill feed, the death handling). Implemented by the adapter, so the server-only
    /// assembly never references FishNet.
    /// </summary>
    public interface IDamageOutput
    {
        void OnDamaged(in DamageEvent damage);

        void OnDeath(in DeathEvent death);

        /// <summary>A player was healed (<see cref="IDamageService.Heal"/>); comes before the damage of the same flush.</summary>
        void OnHealed(int entityId, int healthCentiHp)
        {
        }
    }

    /// <summary>Totals of the damage service since start (server stats <c>damage</c>).</summary>
    public struct DamageStats
    {
        /// <summary>Hits handed in (each pellet counts).</summary>
        public int Hits;

        /// <summary>Damage events applied (pellets of one shot on one victim merged).</summary>
        public int Events;

        public int Deaths;

        /// <summary>Deaths whose killer died in the same flush (same-tick trades, both counted).</summary>
        public int TradeDeaths;

        /// <summary>Hits on a player that was dead before the flush (dropped) or killed earlier in it (overkill, dropped).</summary>
        public int HitsOnDead;

        /// <summary>Hits on a player the service does not know (not registered or despawned; dropped).</summary>
        public int HitsOnUnknown;

        /// <summary>Hits that a rule did not allow (<see cref="DamageRules"/>; dropped).</summary>
        public int Refused;

        /// <summary>Hits that did no damage (a weapon without damage, a region multiplier of 0).</summary>
        public int ZeroDamage;

        /// <summary>Hits dropped because the batch was full (never expected).</summary>
        public int Overflow;

        public long DamageCentiHp;

        /// <summary>The most entries one tick's batch held.</summary>
        public int BatchMax;
    }

    /// <summary>What players wear against hits, for <see cref="IDamageService"/>. The item server answers it.</summary>
    public interface IArmorSource
    {
        /// <summary>Share of a hit on <paramref name="region"/> that the player's armor stops, permille.</summary>
        int ArmorPermille(int entityId, HitboxRegion region);

        /// <summary>The armor on <paramref name="region"/> stopped this much of a hit and wears.</summary>
        void OnStopped(int entityId, HitboxRegion region, int centiHp);
    }

    /// <summary>
    /// Server-only health and damage (ADR 005 W9, W10): integer centi-HP per player, region multipliers and falloff from
    /// the weapon's baked settings (<see cref="DamageModel"/>), every hit of a server tick batched and applied in that
    /// tick's flush (the adapter's post-tick), in a fixed order that does not depend on object or arrival order, so
    /// same-tick mutual kills both count. Implemented by <c>Game.Net.Server.DamageService</c>, created by type name
    /// (<see cref="NetServices.Damage"/>); null in client builds.
    /// </summary>
    public interface IDamageService : IShotResultSink
    {
        /// <summary>The rules in use (max health, kill feed mode; <see cref="CombatRulesSettings.Default"/> until set).</summary>
        CombatRulesSettings Rules { get; }

        void Configure(in CombatRulesSettings rules);

        /// <summary>What players wear; null = nobody wears anything.</summary>
        IArmorSource Armor { get; set; }

        /// <summary>A player spawned, alive. <paramref name="centiHp"/> 0 = full health. Registering again starts over.</summary>
        void Register(int entityId, int clientId, int centiHp = 0);

        /// <summary>A player despawned: forget it (pending hits on it are dropped at the next flush).</summary>
        void Remove(int entityId);

        bool IsRegistered(int entityId);

        bool IsAlive(int entityId);

        /// <summary>Current health, centi-HP (0 when dead or unknown).</summary>
        int HealthCentiHp(int entityId);

        /// <summary>
        /// Gives a living player health, at most up to full; its owner is told in the next flush. False when it is dead,
        /// unknown or had full health.
        /// </summary>
        bool Heal(int entityId, int centiHp);

        /// <summary>Hits waiting for the next flush.</summary>
        int Pending { get; }

        /// <summary>
        /// Server, once per tick after every hit of the tick was handed in (the adapter's post-tick, after the projectiles
        /// advanced): applies the batch and reports through <paramref name="output"/>.
        /// </summary>
        void Flush(uint serverTick, IDamageOutput output);

        DamageStats Stats { get; }

        /// <summary>Forgets every player, the batch and the totals (server start/stop).</summary>
        void Reset();
    }

    /// <summary>
    /// Server: what the survival feature (ADR 023) offers to features that cannot see it. Null without it. Main thread only.
    /// </summary>
    public static class SurvivalHooks
    {
        /// <summary>
        /// The admin's heal (D15): stops the bleeding and fills food and water of a character. False = nothing changed, or
        /// the character is not known.
        /// </summary>
        public static Func<Guid, bool> Refill { get; set; }

        /// <summary>
        /// TEST ONLY (<c>-survivalKit N</c>): every new life gets this many of each item that heals, stops bleeding, feeds or
        /// quenches thirst, in the backpack with its starter kit (the same journaled kit). 0 = off, as on a real server.
        /// </summary>
        public static int TestKitEach { get; set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Refill = null;
            TestKitEach = 0;
        }
    }

    /// <summary>The wire fields of a kill feed line (<see cref="KillFeed.ToWire"/>; about 8 B).</summary>
    public struct KillFeedWire
    {
        public ushort KillerClientId;
        public ushort VictimClientId;

        /// <summary>The weapon's catalog index; 255 = unknown.</summary>
        public byte WeaponIndex;

        public byte Region;
        public ushort DistanceDm;
    }

    /// <summary>Who receives a kill feed line (ADR 005 W10, <see cref="KillFeedMode"/> in the combat rules).</summary>
    public static class KillFeed
    {
        /// <summary>The attacker's client id when a zombie did it (ADR 006 Z9; -1 stays "unknown").</summary>
        public const int ZombieClientId = -2;

        /// <summary>The attacker's client id when the map did it: the player drowned (ADR 008).</summary>
        public const int WaterClientId = -3;

        /// <summary>The attacker's client id when empty food or water did it: the player starved (ADR 023 S5).</summary>
        public const int HungerClientId = -4;

        /// <summary>
        /// The weapon index of a bleeding hit (ADR 023 S5): the attacker is whoever started the bleeding, the kill feed and
        /// the death screen say "bled out". Below 255 (unknown), so it survives the wire; no catalog gets this far.
        /// </summary>
        public const int BledOutWeaponIndex = 254;

        private const ushort ZombieWireId = ushort.MaxValue - 1;
        private const ushort WaterWireId = ushort.MaxValue - 2;
        private const ushort HungerWireId = ushort.MaxValue - 3;

        // Nobody known (-1): bleeding from a save, or an attacker that has gone. Never client 0 (ADR 023 S5).
        private const ushort UnknownWireId = ushort.MaxValue - 4;

        /// <summary>Whether client <paramref name="recipientClientId"/> gets the line of a kill.</summary>
        public static bool Sends(KillFeedMode mode, int recipientClientId, int killerClientId, int victimClientId) =>
            mode switch
            {
                KillFeedMode.Global => true,
                KillFeedMode.InvolvedOnly => recipientClientId == killerClientId || recipientClientId == victimClientId,
                _ => false,
            };

        /// <summary>
        /// The kill feed line of <paramref name="death"/> as it goes on the wire (ADR 005 "Other messages", <c>KillEvent</c>:
        /// killer and victim client ids u16, weapon index u8 with 255 = unknown, region u8, distance dm u16): what the
        /// adapter's <c>KillFeedBroadcast</c> carries, field by field.
        /// </summary>
        public static KillFeedWire ToWire(in DeathEvent death) => new KillFeedWire
        {
            KillerClientId = death.KillerClientId == ZombieClientId
                ? ZombieWireId
                : death.KillerClientId == WaterClientId ? WaterWireId
                : death.KillerClientId == HungerClientId ? HungerWireId
                : death.KillerClientId < 0 ? UnknownWireId
                : (ushort)Mathf.Clamp(death.KillerClientId, 0, UnknownWireId - 1),
            VictimClientId = (ushort)Mathf.Clamp(death.VictimClientId, 0, ushort.MaxValue),
            WeaponIndex = (byte)(death.WeaponIndex >= 0 && death.WeaponIndex < 255 ? death.WeaponIndex : 255),
            Region = (byte)death.Region,
            DistanceDm = DistanceDm(death.DistanceCm),
        };

        /// <summary>The client's kill feed line from the wire fields (255 = unknown weapon, -1; an unknown killer, -1).</summary>
        public static KillFeedLine FromWire(in KillFeedWire wire) => new KillFeedLine
        {
            KillerClientId = wire.KillerClientId == ZombieWireId ? ZombieClientId
                : wire.KillerClientId == WaterWireId ? WaterClientId
                : wire.KillerClientId == HungerWireId ? HungerClientId
                : wire.KillerClientId == UnknownWireId ? -1 : wire.KillerClientId,
            VictimClientId = wire.VictimClientId,
            WeaponIndex = wire.WeaponIndex == 255 ? -1 : wire.WeaponIndex,
            Region = (HitboxRegion)wire.Region,
            DistanceMetres = wire.DistanceDm / 10f,
        };

        /// <summary>A distance in centimetres as the kill feed's decimetres (u16, saturating).</summary>
        public static ushort DistanceDm(int distanceCm) =>
            (ushort)(distanceCm <= 0 ? 0 : distanceCm >= ushort.MaxValue * 10 ? ushort.MaxValue : (distanceCm + 5) / 10);

        /// <summary>The yaw (degrees, 0 = +Z, clockwise from above) from <paramref name="victim"/> towards <paramref name="origin"/>.</summary>
        public static float YawTowards(Vector3 victim, Vector3 origin)
        {
            var d = origin - victim;
            return d.x * d.x + d.z * d.z > 1e-8f ? Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg : 0f;
        }
    }
}

namespace Game.Net.Combat
{
    /// <summary>The shooter's server confirmation of a hit (ADR 005 W12: hit markers come only from the server).</summary>
    public struct HitConfirmInfo
    {
        /// <summary>The network object id of the player hit.</summary>
        public int TargetId;

        public HitboxRegion Region;

        /// <summary>Damage dealt by this shot to that player, centi-HP.</summary>
        public int DamageCentiHp;

        public bool Killed;

        /// <summary>A zombie's helmet stopped it: the head took nothing (ADR 015).</summary>
        public bool Blocked;
    }

    /// <summary>The victim's notice of damage taken (ADR 005 W12): amount and the direction it came from.</summary>
    public struct DamagedInfo
    {
        public int AmountCentiHp;

        /// <summary>World yaw from the victim towards the shot's origin, degrees (quantized to 256 steps).</summary>
        public float FromYaw;
    }

    /// <summary>One kill feed line (ADR 005 W10; names are "Player &lt;clientId&gt;" until accounts exist).</summary>
    public struct KillFeedLine
    {
        public int KillerClientId;
        public int VictimClientId;

        /// <summary>The weapon's catalog index (-1 = unknown).</summary>
        public int WeaponIndex;

        public HitboxRegion Region;
        public float DistanceMetres;
    }

    /// <summary>
    /// The local player's death (ADR 005 W10): who killed it and how, and when the server respawns it. The death screen
    /// shows it until the local player spawns again.
    /// </summary>
    public struct LocalDeathInfo
    {
        /// <summary>The killer's client id (-1 = unknown, e.g. a despawned attacker).</summary>
        public int KillerClientId;

        /// <summary>The weapon's catalog index (-1 = unknown) and its id (resolved by the adapter from the local catalog).</summary>
        public int WeaponIndex;

        public string WeaponId;
        public HitboxRegion Region;
        public float DistanceMetres;

        /// <summary>Seconds from the death until the server respawns the player (the combat rules' death screen time).</summary>
        public float RespawnSeconds;
    }

    /// <summary>
    /// Client: the server's combat messages for this client, without netcode types (the HUD in Game.UI subscribes; the
    /// FishNet adapter raises them). Main thread only; cleared on play-mode start.
    /// </summary>
    public static class ClientCombatEvents
    {
        /// <summary>The local player's health, centi-HP, as the server's owner-only SyncVar last said (-1 = unknown).</summary>
        public static int LocalHealthCentiHp { get; private set; } = -1;

        /// <summary>This client's id on the server (the kill feed's "You"; -1 = unknown). Set when the local player spawns.</summary>
        public static int LocalClientId { get; private set; } = -1;

        public static void SetLocalClientId(int clientId) => LocalClientId = clientId;

        public static event System.Action<int> LocalHealthChanged;
        public static event System.Action<HitConfirmInfo> HitConfirmed;
        public static event System.Action<DamagedInfo> Damaged;
        public static event System.Action<KillFeedLine> KillFeed;

        /// <summary>The local player died (ADR 005 W10); the death screen runs until it spawns again.</summary>
        public static event System.Action<LocalDeathInfo> LocalDied;

        /// <summary>The local player's newest death, and whether it is still dead (no new local player yet).</summary>
        public static LocalDeathInfo LastDeath { get; private set; }

        public static bool LocalDead { get; private set; }

        public static void RaiseLocalHealth(int centiHp)
        {
            if (centiHp > 0)
            {
                LocalDead = false; // a (re)spawned local player
            }

            LocalHealthCentiHp = centiHp;
            LocalHealthChanged?.Invoke(centiHp);
        }

        /// <summary>The local player's gun fired (prediction): its strength, about 0.4 to 1.6.</summary>
        public static event System.Action<float> LocalShot;

        public static void RaiseLocalShot(float strength) => LocalShot?.Invoke(strength);

        public static void RaiseHitConfirmed(in HitConfirmInfo info) => HitConfirmed?.Invoke(info);

        public static void RaiseDamaged(in DamagedInfo info) => Damaged?.Invoke(info);

        public static void RaiseKillFeed(in KillFeedLine line) => KillFeed?.Invoke(line);

        public static void RaiseLocalDied(in LocalDeathInfo info)
        {
            LastDeath = info;
            LocalDead = true;
            LocalDied?.Invoke(info);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            LocalHealthCentiHp = -1;
            LocalClientId = -1;
            LocalHealthChanged = null;
            HitConfirmed = null;
            Damaged = null;
            KillFeed = null;
            LocalDied = null;
            LocalShot = null;
            LastDeath = default;
            LocalDead = false;
        }
    }
}
