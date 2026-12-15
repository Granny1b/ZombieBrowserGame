using System;

namespace Game.Contracts.Content
{
    /// <summary>
    /// A weapon as published by the Weapon Creator and stored per content version (ADR 005 "WeaponDefinition fields",
    /// W14). Integer units throughout (ms, permille, millidegrees, cm, cm/s, centi-HP, RPM), so a definition round-trips
    /// exactly; enumerations are lower-case strings (<see cref="WeaponClasses"/>, <see cref="WeaponSlots"/>,
    /// <see cref="FireModes"/>, <see cref="AttachmentSlots"/>). Validation lives in the client's <c>WeaponDefinition</c>
    /// and is repeated by the API on publish.
    /// </summary>
    [Serializable]
    public class WeaponDefinitionDto
    {
        /// <summary>Item id, <c>weapon.*</c>.</summary>
        public string id;

        /// <summary>Name shown to players.</summary>
        public string displayName;

        /// <summary>One of <see cref="WeaponClasses"/>.</summary>
        public string weaponClass;

        /// <summary>One of <see cref="WeaponSlots"/>.</summary>
        public string slot;

        /// <summary>Fire modes the weapon has, each one of <see cref="FireModes"/>.</summary>
        public string[] fireModes;

        /// <summary>The mode on equip, one of <see cref="FireModes"/>.</summary>
        public string defaultFireMode;

        /// <summary>Rounds (or swings) per minute.</summary>
        public int rpm;

        /// <summary>Shots per burst.</summary>
        public int burstCount;

        /// <summary>Rate inside a burst, rounds per minute.</summary>
        public int burstRpm;

        /// <summary>Pause after a burst, milliseconds.</summary>
        public int burstCooldownMs;

        /// <summary>Damage per bullet or pellet, centi-HP.</summary>
        public int damageCentiHp;

        /// <summary>Pellets per shot.</summary>
        public int pelletCount;

        /// <summary>Head multiplier, permille.</summary>
        public int headMultiplierPermille;

        /// <summary>Torso multiplier, permille; 0 = the combat rules' default.</summary>
        public int torsoOverridePermille;

        /// <summary>Legs multiplier, permille; 0 = the combat rules' default.</summary>
        public int legsOverridePermille;

        /// <summary>Damage falloff keys, sorted by distance.</summary>
        public FalloffKeyDto[] falloff;

        /// <summary>Armor penetration, permille.</summary>
        public int armorPenetrationPermille;

        /// <summary>Longest shot, centimetres.</summary>
        public int maxRangeCm;

        /// <summary>The range the weapon is balanced for, centimetres.</summary>
        public int effectiveRangeCm;

        /// <summary>Allows a one-shot headshot for a non-sniper.</summary>
        public bool allowOneShotHeadshot;

        /// <summary>Ammo item it loads (<c>ammo.*</c>); empty for melee.</summary>
        public string ammoId;

        /// <summary>Other ammo ids it accepts (Phase 4).</summary>
        public string[] compatibleAmmoIds;

        /// <summary>Rounds per magazine.</summary>
        public int magazineSize;

        /// <summary>Reload with rounds left, milliseconds.</summary>
        public int reloadTacticalMs;

        /// <summary>Reload from empty, milliseconds.</summary>
        public int reloadEmptyMs;

        /// <summary>Loads one round at a time.</summary>
        public bool perShellReload;

        /// <summary>Per-shell reload: start, milliseconds.</summary>
        public int reloadStartMs;

        /// <summary>Per-shell reload: per round, milliseconds.</summary>
        public int reloadPerRoundMs;

        /// <summary>Per-shell reload: end, milliseconds.</summary>
        public int reloadEndMs;

        /// <summary>Draw time, milliseconds.</summary>
        public int equipMs;

        /// <summary>Put-away time, milliseconds.</summary>
        public int holsterMs;

        /// <summary>Hip cone half-angle, millidegrees.</summary>
        public int spreadHipMillideg;

        /// <summary>Aiming cone half-angle, millidegrees.</summary>
        public int spreadAdsMillideg;

        /// <summary>Added per m/s of speed, millidegrees.</summary>
        public int spreadMovingMillidegPerMps;

        /// <summary>Cone multiplier while crouched, permille.</summary>
        public int crouchSpreadPermille;

        /// <summary>Bloom per shot, millidegrees.</summary>
        public int bloomPerShotMillideg;

        /// <summary>Largest bloom, millidegrees.</summary>
        public int bloomMaxMillideg;

        /// <summary>Authored pellet directions (empty = random pellets).</summary>
        public PelletOffsetDto[] pelletPattern;

        /// <summary>Jitter around each authored pellet, permille of the cone.</summary>
        public int pelletJitterPermille;

        /// <summary>Enforced recoil kicks.</summary>
        public RecoilKickDto[] recoilPattern;

        /// <summary>Index the recoil pattern repeats from.</summary>
        public int recoilLoopStart;

        /// <summary>Spray-index units recovered per second.</summary>
        public int recoveryPerSecond;

        /// <summary>Recoil while aiming, permille.</summary>
        public int adsRecoilPermille;

        /// <summary>A simulated bullet instead of hitscan.</summary>
        public bool projectile;

        /// <summary>Muzzle velocity, cm/s.</summary>
        public int muzzleVelocityCmPerS;

        /// <summary>Gravity, permille of 9.81 m/s².</summary>
        public int gravityPermille;

        /// <summary>Zero distance, centimetres.</summary>
        public int zeroDistanceCm;

        /// <summary>Longest flight, milliseconds.</summary>
        public int maxFlightMs;

        /// <summary>Melee wind-up, milliseconds.</summary>
        public int windupMs;

        /// <summary>Melee active window, milliseconds.</summary>
        public int activeMs;

        /// <summary>Melee recovery, milliseconds.</summary>
        public int recoveryMs;

        /// <summary>Melee reach, centimetres.</summary>
        public int reachCm;

        /// <summary>Melee sweep radius, centimetres.</summary>
        public int sweepRadiusCm;

        /// <summary>How far the shot is heard, centimetres (Phase 6).</summary>
        public int noiseRadiusCm;

        /// <summary>Attachment slots, each one of <see cref="AttachmentSlots"/> (data only in Phase 3).</summary>
        public string[] attachmentSlots;

        /// <summary>Presentation: model asset id.</summary>
        public string modelId;

        /// <summary>Presentation: icon asset id.</summary>
        public string iconId;

        /// <summary>Presentation: fire sound id.</summary>
        public string fireSoundId;

        /// <summary>Presentation: dry-fire sound id.</summary>
        public string dryFireSoundId;

        /// <summary>Presentation: reload sound id.</summary>
        public string reloadSoundId;

        /// <summary>Presentation: muzzle flash effect id.</summary>
        public string muzzleFlashFxId;

        /// <summary>Presentation: tracer effect id.</summary>
        public string tracerFxId;

        /// <summary>Presentation: impact effect id.</summary>
        public string impactFxId;
    }
}
