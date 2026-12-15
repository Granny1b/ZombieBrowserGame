using Game.Api.Data;
using Game.Contracts.Content;

namespace Game.Api.Content;

/// <summary>
/// Checks a publish before it is stored: structure, id references, allowed strings and value ranges (ADR 005 W14).
/// The ranges and wire limits repeat the Unity client's <c>WeaponDefinition.Validate</c>, <c>AmmoDefinition.Validate</c>
/// and <c>CombatRulesDefinition.Validate</c>; keep them in step, and never stricter, or the Weapon Creator could not
/// publish what it calls valid. Balance (TTK floor, shots to kill, one-shot headshots, holster plus equip against the
/// fire rate) is judged only by the client, with the game's own models.
/// </summary>
internal static class WeaponContentValidator
{
    private const int TickRate = 30;                                  // CombatUnits.TickRate
    private const int MaxRpm = 60 * TickRate;                         // FireTiming.MaxRpm: one shot per tick
    private const int MaxPhaseMs = (255 * 1000 + 499) / TickRate;     // CombatUnits.MaxPhaseMs: a phase is one byte of ticks
    private const int OneTickMs = (1000 + TickRate / 2) / TickRate;   // CombatUnits.TicksToMs(1)
    private const int MaxWeapons = byte.MaxValue;                     // the wire's weapon index is a byte
    private const int MaxPellets = 16;
    private const int MaxBurstCount = 3;
    private const int MaxMagazine = byte.MaxValue;
    private const int MaxFlightMs = 1000;
    private const int MaxKickMillideg = 20000;
    private const int ContentHashLength = 8;
    private const int MaxNotesLength = 4000;

    private const string WeaponIdPrefix = "weapon.";
    private const string AmmoIdPrefix = "ammo.";

    private static readonly string[] AllWeaponClasses =
        [WeaponClasses.Pistol, WeaponClasses.Shotgun, WeaponClasses.AssaultRifle, WeaponClasses.Sniper, WeaponClasses.Melee];

    private static readonly string[] AllWeaponSlots =
        [WeaponSlots.Primary, WeaponSlots.Secondary, WeaponSlots.Sidearm, WeaponSlots.Melee];

    private static readonly string[] AllFireModes = [FireModes.Semi, FireModes.Burst, FireModes.Auto];

    private static readonly string[] AllAttachmentSlots =
        [AttachmentSlots.Optic, AttachmentSlots.Muzzle, AttachmentSlots.Grip, AttachmentSlots.Magazine, AttachmentSlots.Stock];

    private static readonly string[] AllRespawnRules = [RespawnRules.FarthestFromKiller, RespawnRules.Random];

    private static readonly string[] AllKillFeedModes = [KillFeedModes.Global, KillFeedModes.InvolvedOnly, KillFeedModes.Off];

    private static readonly string[] AllSpreadSeedModes = [SpreadSeedModes.Hybrid, SpreadSeedModes.Shared];

    /// <summary>Every problem of the request, empty when it can be stored.</summary>
    public static string[] Validate(PublishContentRequest request)
    {
        // Another layout: the other checks would only report follow-up errors.
        if (request.schemaVersion != ContentSchema.Version)
        {
            return [$"Schema version {request.schemaVersion} is not supported; this API stores version {ContentSchema.Version}."];
        }

        var p = new ProblemList();
        ValidateHeader(p, request);

        var ammo = request.ammo ?? [];
        var ammoById = new Dictionary<string, AmmoDefinitionDto>(StringComparer.Ordinal);
        for (var i = 0; i < ammo.Length; i++)
        {
            if (ammo[i] is not { } entry)
            {
                p.Add($"Ammo entry {i} is empty.");
                continue;
            }

            p.Scope = entry.id ?? $"ammo[{i}]";
            ValidateAmmo(p, entry);
            if (entry.id is not null && !ammoById.TryAdd(entry.id, entry))
            {
                p.Add("Listed twice.");
            }

            p.Scope = null;
        }

        var weapons = request.weapons ?? [];
        if (weapons.Length is 0 or > MaxWeapons)
        {
            p.Add($"{weapons.Length} weapons: a catalog has 1..{MaxWeapons}.");
            return p.ToArray();
        }

        var weaponIds = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < weapons.Length; i++)
        {
            if (weapons[i] is not { } weapon)
            {
                p.Add($"Weapon entry {i} is empty.");
                continue;
            }

            p.Scope = weapon.id ?? $"weapons[{i}]";
            ValidateWeapon(p, weapon, request.rules, ammoById);
            if (weapon.id is not null && !weaponIds.Add(weapon.id))
            {
                p.Add("Listed twice.");
            }

            p.Scope = null;
        }

        return p.ToArray();
    }

    private static void ValidateHeader(ProblemList p, PublishContentRequest request)
    {
        if (request.contentHash is not { Length: ContentHashLength } hash
            || !hash.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'))
        {
            p.Add($"The content hash must be {ContentHashLength} lower-case hex digits.");
        }

        if (request.baseVersionId < 0)
        {
            p.Add($"Base version {request.baseVersionId} must be 0 (first publish) or a version id.");
        }

        // One line, because it is shown in lists.
        if (string.IsNullOrWhiteSpace(request.publishedBy)
            || request.publishedBy.Trim().Length > ContentVersion.PublishedByMaxLength
            || request.publishedBy.Any(char.IsControl))
        {
            p.Add($"publishedBy must be a name of 1..{ContentVersion.PublishedByMaxLength} characters on one line.");
        }

        if (request.notes is { Length: > MaxNotesLength })
        {
            p.Add($"The notes are longer than {MaxNotesLength} characters.");
        }

        Storable(p, "The notes", request.notes);

        if (request.rules is null)
        {
            p.Add("The combat rules are missing.");
            return;
        }

        p.Scope = "rules";
        ValidateRules(p, request.rules);
        p.Scope = null;
    }

    private static void ValidateRules(ProblemList p, CombatRulesDto r)
    {
        Range(p, "Max health (centi-HP)", r.maxHealthCentiHp, 100, 1000000);
        Range(p, "Head multiplier (permille)", r.headPermille, 1, 10000);
        Range(p, "Torso multiplier (permille)", r.torsoPermille, 1, 10000);
        Range(p, "Legs multiplier (permille)", r.legsPermille, 1, 10000);
        Range(p, "Death screen (ms)", r.deathScreenMs, 0, 60000);
        OneOf(p, "Respawn rule", r.respawnRule, AllRespawnRules);
        OneOf(p, "Kill feed mode", r.killFeedMode, AllKillFeedModes);
        OneOf(p, "Spread seed mode", r.spreadSeedMode, AllSpreadSeedModes);
        Range(p, "Semi RPM cap", r.semiRpmCap, 1, MaxRpm);
        Range(p, "TTK floor (ms)", r.ttkFloorMs, 0, 10000);
        foreach (var tier in r.armorPreviewTiersPermille ?? [])
        {
            Range(p, "Armor preview tier (permille)", tier, 0, 1000);
        }

        Falloff(p, "Pellet hit fractions", r.pelletHitFractions, minMultiplier: 0);
    }

    private static void ValidateAmmo(ProblemList p, AmmoDefinitionDto a)
    {
        ItemId(p, "Id", a.id, AmmoIdPrefix);
        DisplayName(p, a.displayName);
        Range(p, "Damage multiplier (permille)", a.damagePermille, 1, 5000);
        Range(p, "Penetration multiplier (permille)", a.penetrationPermille, 0, 5000);
        Range(p, "Pellet count override", a.pelletCountOverride, 0, MaxPellets);
        Range(p, "Velocity multiplier (permille)", a.velocityPermille, 1, 5000);
        Storable(p, "Model id", a.modelId);
    }

    private static void ValidateWeapon(
        ProblemList p, WeaponDefinitionDto w, CombatRulesDto? rules, Dictionary<string, AmmoDefinitionDto> ammoById)
    {
        var melee = w.weaponClass == WeaponClasses.Melee;
        ItemId(p, "Id", w.id, WeaponIdPrefix);
        DisplayName(p, w.displayName);
        OneOf(p, "Weapon class", w.weaponClass, AllWeaponClasses);
        OneOf(p, "Slot", w.slot, AllWeaponSlots);
        if (melee != (w.slot == WeaponSlots.Melee))
        {
            p.Add(melee ? "A melee weapon belongs in the melee slot." : "Only melee weapons go in the melee slot.");
        }

        ValidateFire(p, w, melee, rules);

        // Damage.
        Range(p, "Damage (centi-HP)", w.damageCentiHp, 1, 1000000);
        Range(p, "Pellet count", w.pelletCount, 1, MaxPellets);
        Range(p, "Head multiplier (permille)", w.headMultiplierPermille, 1, 10000);
        Range(p, "Torso override (permille, 0 = default)", w.torsoOverridePermille, 0, 10000);
        Range(p, "Legs override (permille, 0 = default)", w.legsOverridePermille, 0, 10000);
        Falloff(p, "Falloff", w.falloff, minMultiplier: 1);
        Range(p, "Armor penetration (permille)", w.armorPenetrationPermille, 0, 1000);
        Range(p, "Max range (cm)", w.maxRangeCm, 1, 100000);
        Range(p, "Effective range (cm)", w.effectiveRangeCm, 1, Math.Max(1, w.maxRangeCm));

        var ammo = ValidateAmmoAndTimings(p, w, melee, ammoById);
        ValidateSpreadAndRecoil(p, w, melee, ammo);

        if (w.projectile)
        {
            if (melee)
            {
                p.Add("A melee weapon cannot fire projectiles.");
            }

            Range(p, "Muzzle velocity (cm/s)", w.muzzleVelocityCmPerS, 1000, 2000000);
            Range(p, "Gravity (permille)", w.gravityPermille, 0, 5000);
            Range(p, "Zero distance (cm)", w.zeroDistanceCm, 0, Math.Max(0, w.maxRangeCm));
            Range(p, "Max flight (ms)", w.maxFlightMs, OneTickMs, MaxFlightMs);
        }

        Range(p, "Noise radius (cm)", w.noiseRadiusCm, 0, 100000);
        Set(p, "Attachment slot", w.attachmentSlots ?? [], AllAttachmentSlots);

        // Presentation ids: whether they are registered is the client's business (AssetRegistry).
        Storable(p, "Model id", w.modelId);
        Storable(p, "Icon id", w.iconId);
        Storable(p, "Fire sound id", w.fireSoundId);
        Storable(p, "Dry-fire sound id", w.dryFireSoundId);
        Storable(p, "Reload sound id", w.reloadSoundId);
        Storable(p, "Muzzle flash id", w.muzzleFlashFxId);
        Storable(p, "Tracer id", w.tracerFxId);
        Storable(p, "Impact id", w.impactFxId);
    }

    private static void ValidateFire(ProblemList p, WeaponDefinitionDto w, bool melee, CombatRulesDto? rules)
    {
        var modes = w.fireModes ?? [];
        Set(p, "Fire mode", modes, AllFireModes);
        if (modes.Length == 0)
        {
            p.Add("It has no fire mode.");
        }

        if (!modes.Contains(w.defaultFireMode, StringComparer.Ordinal))
        {
            p.Add($"Default fire mode '{w.defaultFireMode}' is not one of the weapon's fire modes.");
        }

        var semiOnly = modes is [FireModes.Semi];
        if (melee && !semiOnly)
        {
            p.Add("Melee: the only fire mode is semi (one swing per press).");
        }

        Range(p, "RPM", w.rpm, 1, MaxRpm);
        if (!melee && semiOnly && rules is not null && w.rpm > rules.semiRpmCap)
        {
            p.Add($"RPM {w.rpm} of a semi-only weapon is above the semi cap {rules.semiRpmCap}.");
        }

        if (!melee && modes.Contains(FireModes.Burst, StringComparer.Ordinal))
        {
            Range(p, "Burst count", w.burstCount, 2, MaxBurstCount);
            Range(p, "Burst RPM", w.burstRpm, 1, MaxRpm);
            Range(p, "Burst cooldown (ms)", w.burstCooldownMs, 0, MaxPhaseMs);
        }
    }

    /// <returns>The weapon's ammo, or null for melee and for an ammo id that is not in the catalog.</returns>
    private static AmmoDefinitionDto? ValidateAmmoAndTimings(
        ProblemList p, WeaponDefinitionDto w, bool melee, Dictionary<string, AmmoDefinitionDto> ammoById)
    {
        AmmoDefinitionDto? ammo = null;
        if (melee)
        {
            if (!string.IsNullOrEmpty(w.ammoId) || w.magazineSize != 0)
            {
                p.Add("Melee: no ammo id and a magazine of 0.");
            }

            Range(p, "Windup (ms)", w.windupMs, 0, MaxPhaseMs);
            Range(p, "Active (ms)", w.activeMs, OneTickMs, MaxPhaseMs);
            Range(p, "Recovery (ms)", w.recoveryMs, 0, MaxPhaseMs);
            Range(p, "Reach (cm)", w.reachCm, 1, 1000);
            Range(p, "Sweep radius (cm)", w.sweepRadiusCm, 0, 200);
        }
        else
        {
            if (ItemId(p, "Ammo id", w.ammoId, AmmoIdPrefix) && !ammoById.TryGetValue(w.ammoId, out ammo))
            {
                p.Add($"Ammo '{w.ammoId}' is not in the catalog.");
            }

            Range(p, "Magazine", w.magazineSize, 1, MaxMagazine);
            if (w.perShellReload)
            {
                Range(p, "Reload start (ms)", w.reloadStartMs, 0, MaxPhaseMs);
                Range(p, "Reload per round (ms)", w.reloadPerRoundMs, 0, MaxPhaseMs);
                Range(p, "Reload end (ms)", w.reloadEndMs, 0, MaxPhaseMs);
            }
            else
            {
                Range(p, "Tactical reload (ms)", w.reloadTacticalMs, 0, MaxPhaseMs);
                Range(p, "Empty reload (ms)", w.reloadEmptyMs, 0, MaxPhaseMs);
            }
        }

        foreach (var id in w.compatibleAmmoIds ?? [])
        {
            ItemId(p, "Compatible ammo id", id, AmmoIdPrefix);
        }

        Range(p, "Equip (ms)", w.equipMs, 0, MaxPhaseMs);
        Range(p, "Holster (ms)", w.holsterMs, 0, MaxPhaseMs);
        return ammo;
    }

    private static void ValidateSpreadAndRecoil(ProblemList p, WeaponDefinitionDto w, bool melee, AmmoDefinitionDto? ammo)
    {
        Range(p, "Hip spread (millideg)", w.spreadHipMillideg, 0, 45000);
        Range(p, "ADS spread (millideg)", w.spreadAdsMillideg, 0, 45000);
        Range(p, "Moving spread (millideg per m/s)", w.spreadMovingMillidegPerMps, 0, 45000);
        Range(p, "Crouch spread (permille)", w.crouchSpreadPermille, 0, 2000);
        Range(p, "Bloom per shot (millideg)", w.bloomPerShotMillideg, 0, 45000);
        Range(p, "Bloom max (millideg)", w.bloomMaxMillideg, 0, 45000);
        Range(p, "Pellet jitter (permille)", w.pelletJitterPermille, 0, 1000);

        // The game uses the pattern only when it has one entry per pellet actually fired (the ammo may override the count).
        var pattern = w.pelletPattern ?? [];
        var pellets = Math.Clamp(ammo is { pelletCountOverride: > 0 } ? ammo.pelletCountOverride : w.pelletCount, 1, MaxPellets);
        if (pattern.Length > 0 && pattern.Length != pellets)
        {
            p.Add($"The pellet pattern has {pattern.Length} entries for {pellets} pellets (one per pellet, or empty).");
        }

        for (var i = 0; i < pattern.Length; i++)
        {
            if (pattern[i] is not { } o)
            {
                p.Add($"Pellet {i} is empty.");
            }
            else if ((long)o.xPermille * o.xPermille + (long)o.yPermille * o.yPermille > 1000L * 1000L)
            {
                p.Add($"Pellet {i} ({o.xPermille}, {o.yPermille}) lies outside the cone (x² + y² must be at most 1000²).");
            }
        }

        var kicks = w.recoilPattern ?? [];
        if (kicks.Length > 0)
        {
            Range(p, "Recoil loop start", w.recoilLoopStart, 0, kicks.Length - 1);
        }

        for (var i = 0; i < kicks.Length; i++)
        {
            if (kicks[i] is not { } kick)
            {
                p.Add($"Recoil kick {i} is empty.");
                continue;
            }

            Range(p, $"Recoil kick {i} pitch (millideg)", kick.pitchMillideg, -MaxKickMillideg, MaxKickMillideg);
            Range(p, $"Recoil kick {i} yaw (millideg)", kick.yawMillideg, -MaxKickMillideg, MaxKickMillideg);
        }

        // A gun needs recovery: nothing else brings its spray index back to 0.
        Range(p, "Recovery per second", w.recoveryPerSecond, melee ? 0 : 1, TickRate * byte.MaxValue);
        Range(p, "ADS recoil (permille)", w.adsRecoilPermille, 0, 2000);
    }

    // ------------------------------------------------------------------ single checks

    private static void Range(ProblemList p, string name, int value, int min, int max)
    {
        if (value < min || value > max)
        {
            p.Add($"{name} {value} must be {min}..{max}.");
        }
    }

    private static void OneOf(ProblemList p, string name, string? value, string[] allowed)
    {
        if (!allowed.Contains(value, StringComparer.Ordinal))
        {
            p.Add($"{name} '{value}' must be one of: {string.Join(", ", allowed)}.");
        }
    }

    private static void Set(ProblemList p, string name, string[] values, string[] allowed)
    {
        foreach (var value in values)
        {
            OneOf(p, name, value, allowed);
        }

        if (values.Distinct(StringComparer.Ordinal).Count() != values.Length)
        {
            p.Add($"{name}: a value is listed twice.");
        }
    }

    /// <summary>Distances strictly increasing from 0, multipliers from <paramref name="minMultiplier"/> to 1000 permille.</summary>
    private static void Falloff(ProblemList p, string name, FalloffKeyDto[]? keys, int minMultiplier)
    {
        var previous = -1;
        for (var i = 0; i < (keys?.Length ?? 0); i++)
        {
            if (keys![i] is not { } key)
            {
                p.Add($"{name}: key {i} is empty.");
                continue;
            }

            if (key.distanceCm <= previous)
            {
                p.Add($"{name}: key {i} at {key.distanceCm} cm must be after the previous key (sorted from 0, no duplicates).");
            }

            Range(p, $"{name}: key {i} multiplier (permille)", key.multiplierPermille, minMultiplier, 1000);
            previous = Math.Max(previous, key.distanceCm);
        }
    }

    /// <summary>The prefix, then lower-case letters, digits, '_' and '.', at most 64 characters (the client's IsItemId).</summary>
    private static bool ItemId(ProblemList p, string name, string? id, string prefix)
    {
        var valid = id is not null
                    && id.Length > prefix.Length
                    && id.Length <= ItemDefinition.DefinitionIdMaxLength
                    && id.StartsWith(prefix, StringComparison.Ordinal)
                    && id.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '.');
        if (!valid)
        {
            p.Add($"{name} '{id}' must start with '{prefix}' and use lower-case letters, digits, '_' and '.' only "
                  + $"(at most {ItemDefinition.DefinitionIdMaxLength} characters).");
        }

        return valid;
    }

    private static void DisplayName(ProblemList p, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            p.Add("The display name is empty.");
        }

        Storable(p, "The display name", value);
    }

    /// <summary>PostgreSQL text and jsonb cannot hold U+0000.</summary>
    private static void Storable(ProblemList p, string name, string? value)
    {
        if (value is not null && value.Contains('\0', StringComparison.Ordinal))
        {
            p.Add($"{name} contains a NUL character.");
        }
    }

    /// <summary>Collects problems, prefixed with the definition they belong to; capped so a broken request gets a short answer.</summary>
    private sealed class ProblemList
    {
        private const int Max = 100;

        private readonly List<string> _problems = [];
        private int _more;

        /// <summary>Id of the definition being checked, or null.</summary>
        public string? Scope { get; set; }

        public void Add(string problem)
        {
            if (_problems.Count == Max)
            {
                _more++;
                return;
            }

            _problems.Add(Scope is null ? problem : $"{Scope}: {problem}");
        }

        public string[] ToArray() => _more == 0 ? [.. _problems] : [.. _problems, $"... and {_more} more."];
    }
}
