namespace Game.Contracts.Content
{
    /// <summary>
    /// Version of the content DTO layout (<see cref="WeaponDefinitionDto"/>, <see cref="AmmoDefinitionDto"/>,
    /// <see cref="CombatRulesDto"/>, <see cref="PublishContentRequest"/>). Layout 1 is not frozen until the first publish
    /// (round 3); bump it for any change after that. Sent in
    /// <see cref="PublishContentRequest.schemaVersion"/>; the API refuses a publish with another version, so an old Weapon
    /// Creator cannot publish a half-filled definition.
    /// </summary>
    public static class ContentSchema
    {
        /// <summary>The current layout version.</summary>
        public const int Version = 1;
    }

    /// <summary>Allowed values of <see cref="WeaponDefinitionDto.weaponClass"/> (strings, not an enum: JsonUtility writes enums as numbers).</summary>
    public static class WeaponClasses
    {
        /// <summary>Handgun.</summary>
        public const string Pistol = "pistol";

        /// <summary>Pellet weapon.</summary>
        public const string Shotgun = "shotgun";

        /// <summary>Automatic rifle.</summary>
        public const string AssaultRifle = "assault_rifle";

        /// <summary>Long-range rifle (the only class allowed a one-shot headshot by default).</summary>
        public const string Sniper = "sniper";

        /// <summary>Melee weapon (swings instead of shots).</summary>
        public const string Melee = "melee";
    }

    /// <summary>Allowed values of <see cref="WeaponDefinitionDto.slot"/>.</summary>
    public static class WeaponSlots
    {
        /// <summary>First long gun.</summary>
        public const string Primary = "primary";

        /// <summary>Second long gun.</summary>
        public const string Secondary = "secondary";

        /// <summary>Handgun slot.</summary>
        public const string Sidearm = "sidearm";

        /// <summary>Melee slot.</summary>
        public const string Melee = "melee";
    }

    /// <summary>Allowed values of <see cref="WeaponDefinitionDto.fireModes"/> and <see cref="WeaponDefinitionDto.defaultFireMode"/>.</summary>
    public static class FireModes
    {
        /// <summary>One shot per trigger press.</summary>
        public const string Semi = "semi";

        /// <summary>A burst of <see cref="WeaponDefinitionDto.burstCount"/> shots per press.</summary>
        public const string Burst = "burst";

        /// <summary>Fires while the trigger is held.</summary>
        public const string Auto = "auto";
    }

    /// <summary>Allowed values of <see cref="WeaponDefinitionDto.attachmentSlots"/> (data only in Phase 3).</summary>
    public static class AttachmentSlots
    {
        /// <summary>Sight.</summary>
        public const string Optic = "optic";

        /// <summary>Suppressor or brake.</summary>
        public const string Muzzle = "muzzle";

        /// <summary>Foregrip.</summary>
        public const string Grip = "grip";

        /// <summary>Extended magazine.</summary>
        public const string Magazine = "magazine";

        /// <summary>Stock.</summary>
        public const string Stock = "stock";
    }

    /// <summary>Allowed values of <see cref="CombatRulesDto.respawnRule"/>.</summary>
    public static class RespawnRules
    {
        /// <summary>The spawn point farthest from the killer.</summary>
        public const string FarthestFromKiller = "farthest_from_killer";

        /// <summary>A random spawn point.</summary>
        public const string Random = "random";
    }

    /// <summary>Allowed values of <see cref="CombatRulesDto.killFeedMode"/>.</summary>
    public static class KillFeedModes
    {
        /// <summary>Every player sees every kill.</summary>
        public const string Global = "global";

        /// <summary>Only the killer and the victim see it.</summary>
        public const string InvolvedOnly = "involved_only";

        /// <summary>No kill feed.</summary>
        public const string Off = "off";
    }

    /// <summary>Allowed values of <see cref="CombatRulesDto.spreadSeedMode"/>.</summary>
    public static class SpreadSeedModes
    {
        /// <summary>Authored shotgun pellets shared, jitter and cone samples from a server secret.</summary>
        public const string Hybrid = "hybrid";

        /// <summary>Everything from a seed the client knows too.</summary>
        public const string Shared = "shared";
    }
}
