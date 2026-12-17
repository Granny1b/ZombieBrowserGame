using System;
using System.Collections.Generic;
using Game.Contracts.Content;
using Game.Net;
using Game.Net.Combat;

namespace Game.Weapons
{
    /// <summary>
    /// Definitions (weapons, ammo, combat rules) to and from the shared content DTOs (ADR 005 W14): the Weapon Creator publishes with
    /// <see cref="ToPublishRequest"/> and pulls with <see cref="Apply(WeaponDefinitionDto, WeaponDefinition, List{string})"/>
    /// (round 3). Every field maps one to one (integer units on both sides), so asset -> DTO -> asset is exact; enums go
    /// on the wire as the lower-case strings of the contracts. Unknown strings are reported and leave the field as it was.
    /// </summary>
    public static class WeaponContentMapper
    {
        // ------------------------------------------------------------------ weapons

        public static WeaponDefinitionDto ToDto(WeaponDefinition d) => new WeaponDefinitionDto
        {
            id = d.Id,
            displayName = d.DisplayName,
            weaponClass = ToWire(d.Class),
            slot = ToWire(d.Slot),
            fireModes = ToWire(d.FireModes),
            defaultFireMode = ToWire(d.DefaultFireMode),
            rpm = d.Rpm,
            burstCount = d.BurstCount,
            burstRpm = d.BurstRpm,
            burstCooldownMs = d.BurstCooldownMs,
            damageCentiHp = d.DamageCentiHp,
            pelletCount = d.PelletCount,
            headMultiplierPermille = d.HeadMultiplierPermille,
            torsoOverridePermille = d.TorsoOverridePermille,
            legsOverridePermille = d.LegsOverridePermille,
            falloff = Map(d.Falloff, k => new FalloffKeyDto { distanceCm = k.DistanceCm, multiplierPermille = k.MultiplierPermille }),
            armorPenetrationPermille = d.ArmorPenetrationPermille,
            maxRangeCm = d.MaxRangeCm,
            effectiveRangeCm = d.EffectiveRangeCm,
            allowOneShotHeadshot = d.AllowOneShotHeadshot,
            ammoId = d.AmmoId ?? string.Empty,
            compatibleAmmoIds = d.CompatibleAmmoIds != null ? (string[])d.CompatibleAmmoIds.Clone() : Array.Empty<string>(),
            magazineSize = d.MagazineSize,
            reloadTacticalMs = d.ReloadTacticalMs,
            reloadEmptyMs = d.ReloadEmptyMs,
            perShellReload = d.PerShellReload,
            reloadStartMs = d.ReloadStartMs,
            reloadPerRoundMs = d.ReloadPerRoundMs,
            reloadEndMs = d.ReloadEndMs,
            equipMs = d.EquipMs,
            holsterMs = d.HolsterMs,
            spreadHipMillideg = d.SpreadHipMillideg,
            spreadAdsMillideg = d.SpreadAdsMillideg,
            spreadMovingMillidegPerMps = d.SpreadMovingMillidegPerMps,
            crouchSpreadPermille = d.CrouchSpreadPermille,
            bloomPerShotMillideg = d.BloomPerShotMillideg,
            bloomMaxMillideg = d.BloomMaxMillideg,
            pelletPattern = Map(d.PelletPattern, o => new PelletOffsetDto { xPermille = o.XPermille, yPermille = o.YPermille }),
            pelletJitterPermille = d.PelletJitterPermille,
            recoilPattern = Map(d.RecoilPattern, k => new RecoilKickDto { pitchMillideg = k.PitchMillideg, yawMillideg = k.YawMillideg }),
            recoilLoopStart = d.RecoilLoopStart,
            recoveryPerSecond = d.RecoveryPerSecond,
            adsRecoilPermille = d.AdsRecoilPermille,
            projectile = d.Projectile,
            muzzleVelocityCmPerS = d.MuzzleVelocityCmPerS,
            gravityPermille = d.GravityPermille,
            zeroDistanceCm = d.ZeroDistanceCm,
            maxFlightMs = d.MaxFlightMs,
            windupMs = d.WindupMs,
            activeMs = d.ActiveMs,
            recoveryMs = d.RecoveryMs,
            reachCm = d.ReachCm,
            sweepRadiusCm = d.SweepRadiusCm,
            noiseRadiusCm = d.NoiseRadiusCm,
            attachmentSlots = ToWire(d.AttachmentSlots),
            modelId = d.ModelId ?? string.Empty,
            iconId = d.IconId ?? string.Empty,
            fireSoundId = d.FireSoundId ?? string.Empty,
            dryFireSoundId = d.DryFireSoundId ?? string.Empty,
            reloadSoundId = d.ReloadSoundId ?? string.Empty,
            muzzleFlashFxId = d.MuzzleFlashFxId ?? string.Empty,
            tracerFxId = d.TracerFxId ?? string.Empty,
            impactFxId = d.ImpactFxId ?? string.Empty,
        };

        /// <summary>Writes <paramref name="dto"/> into <paramref name="d"/>; unknown enum strings go to <paramref name="problems"/>.</summary>
        public static void Apply(WeaponDefinitionDto dto, WeaponDefinition d, List<string> problems)
        {
            d.Id = dto.id ?? string.Empty;
            d.DisplayName = dto.displayName ?? string.Empty;
            if (TryParseClass(dto.weaponClass, out var weaponClass))
            {
                d.Class = weaponClass;
            }
            else
            {
                problems?.Add($"{dto.id}: unknown weapon class '{dto.weaponClass}'.");
            }

            if (TryParseSlot(dto.slot, out var slot))
            {
                d.Slot = slot;
            }
            else
            {
                problems?.Add($"{dto.id}: unknown slot '{dto.slot}'.");
            }

            var modes = FireModeFlags.None;
            foreach (var mode in dto.fireModes ?? Array.Empty<string>())
            {
                if (TryParseFireMode(mode, out var m))
                {
                    modes |= CombatUnits.ToFlag(m);
                }
                else
                {
                    problems?.Add($"{dto.id}: unknown fire mode '{mode}'.");
                }
            }

            d.FireModes = modes;
            if (TryParseFireMode(dto.defaultFireMode, out var defaultMode))
            {
                d.DefaultFireMode = defaultMode;
            }
            else
            {
                problems?.Add($"{dto.id}: unknown default fire mode '{dto.defaultFireMode}'.");
            }

            d.Rpm = dto.rpm;
            d.BurstCount = dto.burstCount;
            d.BurstRpm = dto.burstRpm;
            d.BurstCooldownMs = dto.burstCooldownMs;
            d.DamageCentiHp = dto.damageCentiHp;
            d.PelletCount = dto.pelletCount;
            d.HeadMultiplierPermille = dto.headMultiplierPermille;
            d.TorsoOverridePermille = dto.torsoOverridePermille;
            d.LegsOverridePermille = dto.legsOverridePermille;
            d.Falloff = Map(dto.falloff, k => new FalloffKey(k.distanceCm, k.multiplierPermille));
            d.ArmorPenetrationPermille = dto.armorPenetrationPermille;
            d.MaxRangeCm = dto.maxRangeCm;
            d.EffectiveRangeCm = dto.effectiveRangeCm;
            d.AllowOneShotHeadshot = dto.allowOneShotHeadshot;
            d.AmmoId = dto.ammoId ?? string.Empty;
            d.CompatibleAmmoIds = dto.compatibleAmmoIds != null ? (string[])dto.compatibleAmmoIds.Clone() : Array.Empty<string>();
            d.MagazineSize = dto.magazineSize;
            d.ReloadTacticalMs = dto.reloadTacticalMs;
            d.ReloadEmptyMs = dto.reloadEmptyMs;
            d.PerShellReload = dto.perShellReload;
            d.ReloadStartMs = dto.reloadStartMs;
            d.ReloadPerRoundMs = dto.reloadPerRoundMs;
            d.ReloadEndMs = dto.reloadEndMs;
            d.EquipMs = dto.equipMs;
            d.HolsterMs = dto.holsterMs;
            d.SpreadHipMillideg = dto.spreadHipMillideg;
            d.SpreadAdsMillideg = dto.spreadAdsMillideg;
            d.SpreadMovingMillidegPerMps = dto.spreadMovingMillidegPerMps;
            d.CrouchSpreadPermille = dto.crouchSpreadPermille;
            d.BloomPerShotMillideg = dto.bloomPerShotMillideg;
            d.BloomMaxMillideg = dto.bloomMaxMillideg;
            d.PelletPattern = Map(dto.pelletPattern, o => new PelletOffset(o.xPermille, o.yPermille));
            d.PelletJitterPermille = dto.pelletJitterPermille;
            d.RecoilPattern = Map(dto.recoilPattern, k => new RecoilKick(k.pitchMillideg, k.yawMillideg));
            d.RecoilLoopStart = dto.recoilLoopStart;
            d.RecoveryPerSecond = dto.recoveryPerSecond;
            d.AdsRecoilPermille = dto.adsRecoilPermille;
            d.Projectile = dto.projectile;
            d.MuzzleVelocityCmPerS = dto.muzzleVelocityCmPerS;
            d.GravityPermille = dto.gravityPermille;
            d.ZeroDistanceCm = dto.zeroDistanceCm;
            d.MaxFlightMs = dto.maxFlightMs;
            d.WindupMs = dto.windupMs;
            d.ActiveMs = dto.activeMs;
            d.RecoveryMs = dto.recoveryMs;
            d.ReachCm = dto.reachCm;
            d.SweepRadiusCm = dto.sweepRadiusCm;
            d.NoiseRadiusCm = dto.noiseRadiusCm;
            var attachments = AttachmentSlotFlags.None;
            foreach (var a in dto.attachmentSlots ?? Array.Empty<string>())
            {
                if (TryParseAttachment(a, out var flag))
                {
                    attachments |= flag;
                }
                else
                {
                    problems?.Add($"{dto.id}: unknown attachment slot '{a}'.");
                }
            }

            d.AttachmentSlots = attachments;
            d.ModelId = dto.modelId ?? string.Empty;
            d.IconId = dto.iconId ?? string.Empty;
            d.FireSoundId = dto.fireSoundId ?? string.Empty;
            d.DryFireSoundId = dto.dryFireSoundId ?? string.Empty;
            d.ReloadSoundId = dto.reloadSoundId ?? string.Empty;
            d.MuzzleFlashFxId = dto.muzzleFlashFxId ?? string.Empty;
            d.TracerFxId = dto.tracerFxId ?? string.Empty;
            d.ImpactFxId = dto.impactFxId ?? string.Empty;
        }

        // ------------------------------------------------------------------ ammo

        public static AmmoDefinitionDto ToDto(AmmoDefinition a) => new AmmoDefinitionDto
        {
            id = a.Id,
            displayName = a.DisplayName,
            damagePermille = a.DamagePermille,
            penetrationPermille = a.PenetrationPermille,
            pelletCountOverride = a.PelletCountOverride,
            velocityPermille = a.VelocityPermille,
            modelId = a.ModelId ?? string.Empty,
        };

        public static void Apply(AmmoDefinitionDto dto, AmmoDefinition a)
        {
            a.Id = dto.id ?? string.Empty;
            a.DisplayName = dto.displayName ?? string.Empty;
            a.DamagePermille = dto.damagePermille;
            a.PenetrationPermille = dto.penetrationPermille;
            a.PelletCountOverride = dto.pelletCountOverride;
            a.VelocityPermille = dto.velocityPermille;
            a.ModelId = dto.modelId ?? string.Empty;
        }

        // ------------------------------------------------------------------ combat rules

        public static CombatRulesDto ToDto(in CombatRulesSettings r) => new CombatRulesDto
        {
            maxHealthCentiHp = r.MaxHealthCentiHp,
            headPermille = r.HeadPermille,
            torsoPermille = r.TorsoPermille,
            legsPermille = r.LegsPermille,
            deathScreenMs = r.DeathScreenMs,
            respawnRule = ToWire(r.RespawnRule),
            killFeedMode = ToWire(r.KillFeedMode),
            spreadSeedMode = ToWire(r.SpreadSeedMode),
            semiRpmCap = r.SemiRpmCap,
            ttkFloorMs = r.TtkFloorMs,
            armorPreviewTiersPermille = r.ArmorPreviewTiersPermille != null
                ? (int[])r.ArmorPreviewTiersPermille.Clone()
                : Array.Empty<int>(),
            pelletHitFractions = Map(r.PelletHitFractions,
                k => new FalloffKeyDto { distanceCm = k.DistanceCm, multiplierPermille = k.MultiplierPermille }),
            rangeTargetsRespawnAtOnce = r.RangeTargetsRespawnAtOnce,
            headshotsKill = r.HeadshotsKill,
        };

        /// <summary>Writes <paramref name="dto"/> into <paramref name="d"/>; unknown enum strings go to <paramref name="problems"/> and leave the field.</summary>
        public static void Apply(CombatRulesDto dto, CombatRulesDefinition d, List<string> problems)
        {
            d.MaxHealthCentiHp = dto.maxHealthCentiHp;
            d.HeadPermille = dto.headPermille;
            d.TorsoPermille = dto.torsoPermille;
            d.LegsPermille = dto.legsPermille;
            d.DeathScreenMs = dto.deathScreenMs;
            if (TryParseRespawnRule(dto.respawnRule, out var respawn))
            {
                d.RespawnRule = respawn;
            }
            else
            {
                problems?.Add($"rules: unknown respawn rule '{dto.respawnRule}'.");
            }

            if (TryParseKillFeedMode(dto.killFeedMode, out var feed))
            {
                d.KillFeedMode = feed;
            }
            else
            {
                problems?.Add($"rules: unknown kill feed mode '{dto.killFeedMode}'.");
            }

            if (TryParseSpreadSeedMode(dto.spreadSeedMode, out var seed))
            {
                d.SpreadSeedMode = seed;
            }
            else
            {
                problems?.Add($"rules: unknown spread seed mode '{dto.spreadSeedMode}'.");
            }

            d.SemiRpmCap = dto.semiRpmCap;
            d.TtkFloorMs = dto.ttkFloorMs;
            d.ArmorPreviewTiersPermille = dto.armorPreviewTiersPermille != null
                ? (int[])dto.armorPreviewTiersPermille.Clone()
                : Array.Empty<int>();
            d.PelletHitFractions = Map(dto.pelletHitFractions, k => new FalloffKey(k.distanceCm, k.multiplierPermille));
            d.RangeTargetsRespawnAtOnce = dto.rangeTargetsRespawnAtOnce;
            d.HeadshotsKill = dto.headshotsKill;
        }

        public static string ToWire(RespawnRule r) => r == RespawnRule.Random ? RespawnRules.Random : RespawnRules.FarthestFromKiller;

        public static bool TryParseRespawnRule(string s, out RespawnRule r)
        {
            switch (s)
            {
                case RespawnRules.FarthestFromKiller: r = RespawnRule.FarthestFromKiller; return true;
                case RespawnRules.Random: r = RespawnRule.Random; return true;
                default: r = default; return false;
            }
        }

        public static string ToWire(KillFeedMode m) => m switch
        {
            KillFeedMode.InvolvedOnly => KillFeedModes.InvolvedOnly,
            KillFeedMode.Off => KillFeedModes.Off,
            _ => KillFeedModes.Global,
        };

        public static bool TryParseKillFeedMode(string s, out KillFeedMode m)
        {
            switch (s)
            {
                case KillFeedModes.Global: m = KillFeedMode.Global; return true;
                case KillFeedModes.InvolvedOnly: m = KillFeedMode.InvolvedOnly; return true;
                case KillFeedModes.Off: m = KillFeedMode.Off; return true;
                default: m = default; return false;
            }
        }

        public static string ToWire(SpreadSeedMode m) => m == SpreadSeedMode.Shared ? SpreadSeedModes.Shared : SpreadSeedModes.Hybrid;

        public static bool TryParseSpreadSeedMode(string s, out SpreadSeedMode m)
        {
            switch (s)
            {
                case SpreadSeedModes.Hybrid: m = SpreadSeedMode.Hybrid; return true;
                case SpreadSeedModes.Shared: m = SpreadSeedMode.Shared; return true;
                default: m = default; return false;
            }
        }

        // ------------------------------------------------------------------ catalog

        /// <summary>
        /// The publish body of <paramref name="catalog"/>: every weapon (catalog order) and ammo type, the combat rules
        /// (the catalog's, or the ADR defaults without an asset: what <see cref="WeaponCatalog.ComputeHash"/> used), its
        /// hash, the version it is based on (the committed manifest's, 0 = first publish) and who publishes.
        /// </summary>
        public static PublishContentRequest ToPublishRequest(WeaponCatalog catalog, string notes, string publishedBy = "")
        {
            var weapons = new List<WeaponDefinitionDto>();
            foreach (var w in catalog.Weapons ?? Array.Empty<WeaponDefinition>())
            {
                if (w != null)
                {
                    weapons.Add(ToDto(w));
                }
            }

            var ammo = new List<AmmoDefinitionDto>();
            foreach (var a in catalog.Ammo ?? Array.Empty<AmmoDefinition>())
            {
                if (a != null)
                {
                    ammo.Add(ToDto(a));
                }
            }

            return new PublishContentRequest
            {
                schemaVersion = ContentSchema.Version,
                contentHash = StableHash.Format(catalog.ComputeHash()),
                notes = notes ?? string.Empty,
                weapons = weapons.ToArray(),
                ammo = ammo.ToArray(),
                rules = ToDto(catalog.BakeRules()),
                baseVersionId = catalog.Manifest != null ? catalog.Manifest.VersionId : 0,
                publishedBy = publishedBy ?? string.Empty,
            };
        }

        // ------------------------------------------------------------------ enum strings

        public static string ToWire(WeaponClass c) => c switch
        {
            WeaponClass.Pistol => WeaponClasses.Pistol,
            WeaponClass.Shotgun => WeaponClasses.Shotgun,
            WeaponClass.AssaultRifle => WeaponClasses.AssaultRifle,
            WeaponClass.Sniper => WeaponClasses.Sniper,
            _ => WeaponClasses.Melee,
        };

        public static bool TryParseClass(string s, out WeaponClass c)
        {
            switch (s)
            {
                case WeaponClasses.Pistol: c = WeaponClass.Pistol; return true;
                case WeaponClasses.Shotgun: c = WeaponClass.Shotgun; return true;
                case WeaponClasses.AssaultRifle: c = WeaponClass.AssaultRifle; return true;
                case WeaponClasses.Sniper: c = WeaponClass.Sniper; return true;
                case WeaponClasses.Melee: c = WeaponClass.Melee; return true;
                default: c = default; return false;
            }
        }

        public static string ToWire(WeaponSlot s) => s switch
        {
            WeaponSlot.Primary => WeaponSlots.Primary,
            WeaponSlot.Secondary => WeaponSlots.Secondary,
            WeaponSlot.Sidearm => WeaponSlots.Sidearm,
            _ => WeaponSlots.Melee,
        };

        public static bool TryParseSlot(string s, out WeaponSlot slot)
        {
            switch (s)
            {
                case WeaponSlots.Primary: slot = WeaponSlot.Primary; return true;
                case WeaponSlots.Secondary: slot = WeaponSlot.Secondary; return true;
                case WeaponSlots.Sidearm: slot = WeaponSlot.Sidearm; return true;
                case WeaponSlots.Melee: slot = WeaponSlot.Melee; return true;
                default: slot = default; return false;
            }
        }

        public static string ToWire(FireMode m) => m switch
        {
            FireMode.Semi => FireModes.Semi,
            FireMode.Burst => FireModes.Burst,
            _ => FireModes.Auto,
        };

        public static bool TryParseFireMode(string s, out FireMode m)
        {
            switch (s)
            {
                case FireModes.Semi: m = FireMode.Semi; return true;
                case FireModes.Burst: m = FireMode.Burst; return true;
                case FireModes.Auto: m = FireMode.Auto; return true;
                default: m = default; return false;
            }
        }

        /// <summary>The set modes in Semi, Burst, Auto order.</summary>
        public static string[] ToWire(FireModeFlags flags)
        {
            var list = new List<string>(3);
            for (var m = FireMode.Semi; m <= FireMode.Auto; m++)
            {
                if (flags.Has(m))
                {
                    list.Add(ToWire(m));
                }
            }

            return list.ToArray();
        }

        private static readonly (AttachmentSlotFlags Flag, string Wire)[] AttachmentNames =
        {
            (AttachmentSlotFlags.Optic, AttachmentSlots.Optic),
            (AttachmentSlotFlags.Muzzle, AttachmentSlots.Muzzle),
            (AttachmentSlotFlags.Grip, AttachmentSlots.Grip),
            (AttachmentSlotFlags.Magazine, AttachmentSlots.Magazine),
            (AttachmentSlotFlags.Stock, AttachmentSlots.Stock),
        };

        public static string[] ToWire(AttachmentSlotFlags flags)
        {
            var list = new List<string>();
            foreach (var (flag, wire) in AttachmentNames)
            {
                if ((flags & flag) != 0)
                {
                    list.Add(wire);
                }
            }

            return list.ToArray();
        }

        public static bool TryParseAttachment(string s, out AttachmentSlotFlags flag)
        {
            foreach (var (f, wire) in AttachmentNames)
            {
                if (s == wire)
                {
                    flag = f;
                    return true;
                }
            }

            flag = AttachmentSlotFlags.None;
            return false;
        }

        private static TOut[] Map<TIn, TOut>(TIn[] source, Func<TIn, TOut> map)
        {
            if (source == null || source.Length == 0)
            {
                return Array.Empty<TOut>();
            }

            var result = new TOut[source.Length];
            for (var i = 0; i < source.Length; i++)
            {
                result[i] = map(source[i]);
            }

            return result;
        }
    }
}
