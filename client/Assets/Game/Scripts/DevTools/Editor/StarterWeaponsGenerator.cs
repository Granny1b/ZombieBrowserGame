using System;
using System.Collections.Generic;
using Game.Net.Combat;
using Game.Net.FishNet.Editor;
using Game.Weapons;
using UnityEditor;
using UnityEngine;

namespace Game.DevTools.Editor
{
    /// <summary>
    /// Creates the Phase 3 starter weapon content (ADR 005 W20, owner decision A "fast TTK") under
    /// <see cref="NetSceneSetup.WeaponContentFolder"/>: 7 weapons, 5 ammo types, the combat rules, the dev starter kit,
    /// the catalog and its manifest. Never overwrites: an existing asset keeps its (tuned) values, a missing one is created
    /// with the ADR values. A starter weapon or ammo type is looked up by id among every asset of its type first (a moved
    /// or renamed asset is used, never duplicated at the default path), and the starter entries are put into the catalog
    /// only when the catalog itself is created: an existing catalog's membership is the owner's (W16 archive removes a
    /// weapon from it; regenerating the grey box must not bring it back or change the content hash; review content-6).
    /// Its missing rules, kit or manifest references are still filled in. The grey-box scene generator runs it first.
    /// <para>
    /// Batch: <c>Unity.exe -batchmode -nographics -quit -projectPath client -logFile &lt;log&gt;
    /// -executeMethod Game.DevTools.Editor.StarterWeaponsGenerator.CreateFromCommandLine</c>
    /// </para>
    /// </summary>
    public static class StarterWeaponsGenerator
    {
        public const string CatalogPath = NetSceneSetup.WeaponCatalogPath;
        public const string WeaponsFolder = NetSceneSetup.WeaponContentFolder + "/Weapons";
        public const string AmmoFolder = NetSceneSetup.WeaponContentFolder + "/Ammo";
        public const string RulesPath = NetSceneSetup.WeaponContentFolder + "/CombatRules.asset";
        public const string StarterKitPath = NetSceneSetup.WeaponContentFolder + "/StarterKit.asset";
        public const string ManifestPath = NetSceneSetup.WeaponContentFolder + "/ContentManifest.asset";

        /// <summary>The starter weapons in catalog order (the wire's weapon index; append only).</summary>
        public static readonly string[] WeaponIds =
        {
            "weapon.pistol_light", "weapon.pistol_heavy", "weapon.shotgun_pump", "weapon.ar_carbine",
            "weapon.ar_battle", "weapon.sniper_bolt", "weapon.melee_fireaxe",
        };

        public static readonly string[] AmmoIds = { "ammo.9mm", "ammo.45acp", "ammo.556", "ammo.762", "ammo.12g" };

        [MenuItem("Tools/Setup/Create Starter Weapons", priority = 3)]
        public static void CreateFromMenu() => EditorTaskRunner.Run("Create Starter Weapons", () => Ensure());

        public static void CreateFromCommandLine() => EditorTaskRunner.Run("Create Starter Weapons", () =>
        {
            var catalog = Ensure();
            var problems = catalog.Validate();
            foreach (var problem in problems)
            {
                Debug.LogWarning("[Weapons] " + problem);
            }

            Debug.Log($"[Weapons] {WeaponCatalog.Describe(catalog)}, {problems.Count} validation problem(s)");
        });

        public static string WeaponPath(string id) => $"{WeaponsFolder}/{id}.asset";

        public static string AmmoPath(string id) => $"{AmmoFolder}/{id}.asset";

        /// <summary>Creates whatever is missing and returns the catalog.</summary>
        public static WeaponCatalog Ensure()
        {
            // With a catalog, its members are the content: a starter id it does not hold (archived, or never added) is
            // only looked up for a missing kit, never created again. Without one, everything is created.
            var existingCatalog = AssetDatabase.LoadAssetAtPath<WeaponCatalog>(NetSceneSetup.WeaponCatalogPath);
            var hasCatalog = existingCatalog != null;
            var ammo = new List<AmmoDefinition>();
            foreach (var id in AmmoIds)
            {
                var found = hasCatalog ? FindById(existingCatalog.Ammo, id, a => a.Id) : null;
                ammo.Add(found != null ? found
                    : hasCatalog ? Find<AmmoDefinition>(AmmoPath(id), a => a.Id == id)
                    : LoadOrCreate<AmmoDefinition>(AmmoPath(id), a => FillAmmo(a, id), a => a.Id == id));
            }

            var weapons = new List<WeaponDefinition>();
            foreach (var id in WeaponIds)
            {
                var found = hasCatalog ? FindById(existingCatalog.Weapons, id, w => w.Id) : null;
                weapons.Add(found != null ? found
                    : hasCatalog ? Find<WeaponDefinition>(WeaponPath(id), w => w.Id == id)
                    : LoadOrCreate<WeaponDefinition>(WeaponPath(id), w => FillWeapon(w, id), w => w.Id == id));
            }

            WeaponVisualsGenerator.Ensure();
            var rules = LoadOrCreate<CombatRulesDefinition>(RulesPath, r => r.ResetToDefaults());
            var manifest = LoadOrCreate<ContentManifest>(ManifestPath, m => { });
            var kit = LoadOrCreate<StarterKitDefinition>(StarterKitPath, k => FillKit(k, weapons, ammo));
            var catalog = LoadOrCreate<WeaponCatalog>(NetSceneSetup.WeaponCatalogPath, c =>
            {
                // A new catalog: the starter content in catalog order (the wire's weapon index). An existing one keeps
                // its own membership (archived weapons stay out, nothing is appended twice).
                c.Weapons = weapons.ToArray();
                c.Ammo = ammo.ToArray();
                c.Rules = rules;
                c.StarterKit = kit;
                c.Manifest = manifest;
            });

            var changed = false;
            if (catalog.Rules == null)
            {
                catalog.Rules = rules;
                changed = true;
            }

            if (catalog.StarterKit == null)
            {
                catalog.StarterKit = kit;
                changed = true;
            }

            if (catalog.Manifest == null)
            {
                catalog.Manifest = manifest;
                changed = true;
            }

            if (changed)
            {
                EditorUtility.SetDirty(catalog);
                AssetDatabase.SaveAssets();
                Debug.Log($"[Weapons] updated {NetSceneSetup.WeaponCatalogPath} (missing rules, kit or manifest reference filled in)");
            }

            return catalog;
        }

        /// <summary>The entry of <paramref name="list"/> with <paramref name="id"/>, or null.</summary>
        private static T FindById<T>(T[] list, string id, Func<T, string> idOf) where T : UnityEngine.Object
        {
            foreach (var item in list ?? Array.Empty<T>())
            {
                if (item != null && idOf(item) == id)
                {
                    return item;
                }
            }

            return null;
        }

        /// <summary>
        /// The asset at <paramref name="path"/> when it matches; else the first asset of the type under Assets/Game that
        /// matches (a moved or renamed starter asset); else null.
        /// </summary>
        private static T Find<T>(string path, Func<T, bool> matches) where T : ScriptableObject
        {
            var asset = AssetDatabase.LoadAssetAtPath<T>(path);
            if (asset != null && matches(asset))
            {
                return asset;
            }

            foreach (var guid in AssetDatabase.FindAssets("t:" + typeof(T).Name, new[] { "Assets/Game" }))
            {
                var found = AssetDatabase.LoadAssetAtPath<T>(AssetDatabase.GUIDToAssetPath(guid));
                if (found != null && matches(found))
                {
                    return found;
                }
            }

            return null;
        }

        /// <summary>
        /// The asset at <paramref name="path"/>; else, with <paramref name="matches"/>, the matching asset anywhere under
        /// Assets/Game (<see cref="Find{T}"/>); else a new one at <paramref name="path"/>, filled by <paramref name="fill"/>.
        /// </summary>
        private static T LoadOrCreate<T>(string path, Action<T> fill, Func<T, bool> matches = null) where T : ScriptableObject
        {
            var asset = AssetDatabase.LoadAssetAtPath<T>(path);
            if (asset != null)
            {
                return asset;
            }

            if (matches != null && (asset = Find(path, matches)) != null)
            {
                return asset;
            }

            EnsureFolder(System.IO.Path.GetDirectoryName(path)?.Replace('\\', '/'));
            asset = ScriptableObject.CreateInstance<T>();
            fill(asset);
            AssetDatabase.CreateAsset(asset, path);
            AssetDatabase.SaveAssets();
            Debug.Log($"[Weapons] created {path}");
            return asset;
        }

        private static void EnsureFolder(string folder)
        {
            if (string.IsNullOrEmpty(folder) || AssetDatabase.IsValidFolder(folder))
            {
                return;
            }

            var parent = System.IO.Path.GetDirectoryName(folder)?.Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, System.IO.Path.GetFileName(folder));
        }

        // ------------------------------------------------------------------ values (ADR 005 W20 table)

        private static void FillAmmo(AmmoDefinition a, string id)
        {
            a.Id = id;
            a.DisplayName = id switch
            {
                "ammo.9mm" => "9mm",
                "ammo.45acp" => ".45 ACP",
                "ammo.556" => "5.56mm",
                "ammo.762" => "7.62mm",
                _ => "12 gauge",
            };
            a.DamagePermille = 1000;
            a.PenetrationPermille = 1000;
            a.PelletCountOverride = 0;
            a.VelocityPermille = 1000;
            a.ModelId = "model." + id;
        }

        private static void FillKit(StarterKitDefinition k, List<WeaponDefinition> weapons, List<AmmoDefinition> ammo)
        {
            // What a character without items starts with (ADR 007 I5, Q5): everything else is loot.
            k.Primary = null;
            k.Secondary = null;
            k.Sidearm = weapons.Find(w => w != null && w.Id == "weapon.pistol_light");
            k.Melee = weapons.Find(w => w != null && w.Id == "weapon.melee_fireaxe");
            k.StartSlot = WeaponSlot.Sidearm;
            k.Reserves = new[]
            {
                new StarterKitDefinition.AmmoReserve { Ammo = ammo.Find(a => a != null && a.Id == "ammo.9mm"), Rounds = 15 },
            };
        }

        /// <summary>Where parts go on a starter weapon (ADR 034): the places its model has (<c>StarterAttachmentsGenerator</c>).</summary>
        public static AttachmentSlotFlags PlacesOf(string id) => id switch
        {
            "weapon.pistol_light" or "weapon.pistol_heavy" or "weapon.sniper_bolt" => AttachmentSlotFlags.Optic | AttachmentSlotFlags.Muzzle,
            "weapon.shotgun_pump" => AttachmentSlotFlags.Optic | AttachmentSlotFlags.Stock,
            "weapon.ar_carbine" or "weapon.ar_battle" =>
                AttachmentSlotFlags.Optic | AttachmentSlotFlags.Muzzle | AttachmentSlotFlags.Grip | AttachmentSlotFlags.Magazine,
            _ => AttachmentSlotFlags.None,
        };

        /// <summary>The ADR 005 starting values of <paramref name="id"/> (public for the definition pin tests).</summary>
        public static void FillWeapon(WeaponDefinition w, string id)
        {
            var name = id.Substring(WeaponDefinition.IdPrefix.Length);
            w.Id = id;
            w.AllowOneShotHeadshot = false;
            w.TorsoOverridePermille = 0;
            w.LegsOverridePermille = 0;
            w.CompatibleAmmoIds = Array.Empty<string>();
            w.PelletCount = 1;
            w.PelletPattern = Array.Empty<PelletOffset>();
            w.PelletJitterPermille = 0;
            w.CrouchSpreadPermille = 800;
            w.AdsRecoilPermille = 700;
            w.HeadMultiplierPermille = 2000;
            w.BurstCount = 3;
            w.BurstRpm = 900;
            w.BurstCooldownMs = 250;
            w.PerShellReload = false;
            w.ReloadStartMs = 0;
            w.ReloadPerRoundMs = 0;
            w.ReloadEndMs = 0;
            w.Projectile = false;
            w.MuzzleVelocityCmPerS = 0;
            w.GravityPermille = 1000;
            w.ZeroDistanceCm = 0;
            w.MaxFlightMs = 1000;
            w.WindupMs = 0;
            w.ActiveMs = 0;
            w.RecoveryMs = 0;
            w.ReachCm = 0;
            w.SweepRadiusCm = 0;
            w.AttachmentSlots = PlacesOf(id);
            w.RecoilLoopStart = 0;
            w.BloomPerShotMillideg = 0;
            w.BloomMaxMillideg = 0;

            switch (id)
            {
                case "weapon.pistol_light":
                    w.DisplayName = "Light pistol";
                    Pistol(w, "ammo.9mm", 400, 2500, 15, 1500, 2000);
                    w.Falloff = new[] { new FalloffKey(1500, 1000), new FalloffKey(5000, 600) };
                    Spread(w, 0, 0, 0, 0, 0);
                    w.RecoilPattern = new[] { new RecoilKick(800, 200), new RecoilKick(800, -200) };
                    w.RecoveryPerSecond = 12;
                    w.NoiseRadiusCm = 6000;
                    w.EffectiveRangeCm = 3000;
                    break;
                case "weapon.pistol_heavy":
                    w.DisplayName = "Heavy pistol";
                    Pistol(w, "ammo.45acp", 200, 4000, 7, 1700, 2300);
                    w.Falloff = new[] { new FalloffKey(2000, 1000), new FalloffKey(6000, 650) };
                    Spread(w, 0, 0, 0, 0, 0);
                    w.RecoilPattern = new[] { new RecoilKick(2000, 400), new RecoilKick(2000, -400) };
                    w.RecoveryPerSecond = 12;
                    w.NoiseRadiusCm = 7500;
                    w.EffectiveRangeCm = 4000;
                    break;
                case "weapon.shotgun_pump":
                    w.DisplayName = "Pump shotgun";
                    w.Class = WeaponClass.Shotgun;
                    w.Slot = WeaponSlot.Primary;
                    w.FireModes = FireModeFlags.Semi;
                    w.DefaultFireMode = FireMode.Semi;
                    w.Rpm = 70;
                    w.DamageCentiHp = 1200;
                    w.PelletCount = 9;
                    w.HeadMultiplierPermille = 1250;
                    w.Falloff = new[] { new FalloffKey(800, 1000), new FalloffKey(3500, 200) };
                    w.ArmorPenetrationPermille = 50;
                    w.MaxRangeCm = 6000;
                    w.EffectiveRangeCm = 1500;
                    w.AmmoId = "ammo.12g";
                    w.MagazineSize = 6;
                    w.ReloadTacticalMs = 0;
                    w.ReloadEmptyMs = 0;
                    w.PerShellReload = true;
                    w.ReloadStartMs = 400;
                    w.ReloadPerRoundMs = 550;
                    w.ReloadEndMs = 500;
                    w.EquipMs = 700;
                    w.HolsterMs = 500;
                    Spread(w, 4000, 3000, 0, 0, 0);
                    w.PelletPattern = new[]
                    {
                        new PelletOffset(0, 0), new PelletOffset(700, 0), new PelletOffset(495, 495),
                        new PelletOffset(0, 700), new PelletOffset(-495, 495), new PelletOffset(-700, 0),
                        new PelletOffset(-495, -495), new PelletOffset(0, -700), new PelletOffset(495, -495),
                    };
                    w.PelletJitterPermille = 250;
                    w.RecoilPattern = new[] { new RecoilKick(3500, 800), new RecoilKick(3500, -800) };
                    w.RecoveryPerSecond = 4;
                    w.NoiseRadiusCm = 9000;
                    break;
                case "weapon.ar_carbine":
                    w.DisplayName = "Carbine";
                    Rifle(w, "ammo.556", 700, 1900, 2200, 2800, 300);
                    w.FireModes = FireModeFlags.Semi | FireModeFlags.Burst | FireModeFlags.Auto;
                    w.Falloff = new[] { new FalloffKey(3000, 1000), new FalloffKey(10000, 700) };
                    Spread(w, 0, 0, 0, 0, 0);
                    w.RecoilPattern = new[]
                    {
                        // 0.45 degrees for shots 1-5, then 0.30 with a +-0.15 degree drift (research table).
                        new RecoilKick(450, 0), new RecoilKick(450, 0), new RecoilKick(450, 0), new RecoilKick(450, 0),
                        new RecoilKick(450, 0), new RecoilKick(300, 150), new RecoilKick(300, -150),
                        new RecoilKick(300, 150), new RecoilKick(300, -150), new RecoilKick(300, 150),
                    };
                    w.RecoilLoopStart = 5;
                    w.RecoveryPerSecond = 15;
                    w.NoiseRadiusCm = 11000;
                    w.EffectiveRangeCm = 6000;
                    break;
                case "weapon.ar_battle":
                    w.DisplayName = "Battle rifle";
                    Rifle(w, "ammo.762", 500, 3000, 2400, 3000, 450);
                    w.FireModes = FireModeFlags.Semi | FireModeFlags.Auto;
                    w.Falloff = new[] { new FalloffKey(4000, 1000), new FalloffKey(12000, 750) };
                    Spread(w, 0, 0, 0, 0, 0);
                    w.RecoilPattern = new[]
                    {
                        new RecoilKick(900, 0), new RecoilKick(900, 250), new RecoilKick(900, -250),
                        new RecoilKick(900, 350), new RecoilKick(600, -350), new RecoilKick(600, 350),
                    };
                    w.RecoilLoopStart = 4;
                    w.RecoveryPerSecond = 10;
                    w.NoiseRadiusCm = 13000;
                    w.EffectiveRangeCm = 8000;
                    break;
                case "weapon.sniper_bolt":
                    w.DisplayName = "Bolt-action rifle";
                    w.Class = WeaponClass.Sniper;
                    w.Slot = WeaponSlot.Primary;
                    w.FireModes = FireModeFlags.Semi;
                    w.DefaultFireMode = FireMode.Semi;
                    w.Rpm = 45;
                    w.DamageCentiHp = 8500;
                    w.HeadMultiplierPermille = 2500;
                    w.Falloff = new[] { new FalloffKey(15000, 1000), new FalloffKey(40000, 850) };
                    w.ArmorPenetrationPermille = 600;
                    w.MaxRangeCm = 30000;
                    w.EffectiveRangeCm = 15000;
                    w.AmmoId = "ammo.762";
                    w.MagazineSize = 5;
                    w.ReloadTacticalMs = 3000;
                    w.ReloadEmptyMs = 3600;
                    w.EquipMs = 1000;
                    w.HolsterMs = 700;
                    Spread(w, 0, 0, 0, 0, 0);
                    w.RecoilPattern = new[] { new RecoilKick(4000, 0) };
                    w.RecoveryPerSecond = 3;
                    w.Projectile = true;
                    w.MuzzleVelocityCmPerS = 45000;
                    w.GravityPermille = 0; // the crosshair is where the bullet goes; only its flight time is left
                    w.ZeroDistanceCm = 5000;
                    w.MaxFlightMs = 1000;
                    w.NoiseRadiusCm = 18000;
                    break;
                case "weapon.melee_fireaxe":
                    w.DisplayName = "Fire axe";
                    w.Class = WeaponClass.Melee;
                    w.Slot = WeaponSlot.Melee;
                    w.FireModes = FireModeFlags.Semi;
                    w.DefaultFireMode = FireMode.Semi;
                    w.Rpm = 80;
                    w.DamageCentiHp = 4500;
                    w.HeadMultiplierPermille = 1500;
                    w.Falloff = Array.Empty<FalloffKey>();
                    w.ArmorPenetrationPermille = 0;
                    w.MaxRangeCm = 200;
                    w.EffectiveRangeCm = 200;
                    w.AmmoId = string.Empty;
                    w.MagazineSize = 0;
                    w.ReloadTacticalMs = 0;
                    w.ReloadEmptyMs = 0;
                    w.EquipMs = 500;
                    w.HolsterMs = 400;
                    Spread(w, 0, 0, 0, 0, 0);
                    w.CrouchSpreadPermille = 1000;
                    w.RecoilPattern = Array.Empty<RecoilKick>();
                    w.RecoveryPerSecond = 0;
                    w.AdsRecoilPermille = 1000;
                    w.WindupMs = 250;
                    w.ActiveMs = 150;
                    w.RecoveryMs = 350;
                    w.ReachCm = 200;
                    w.SweepRadiusCm = 30;
                    w.NoiseRadiusCm = 800;
                    break;
                default:
                    throw new ArgumentException($"no starter values for '{id}'");
            }

            w.ModelId = id;
            w.IconId = "icon." + id;
            w.FireSoundId = $"sfx.weapon.{name}.fire";
            w.DryFireSoundId = w.Class == WeaponClass.Melee ? string.Empty : $"sfx.weapon.{name}.dryfire";
            w.ReloadSoundId = w.Class == WeaponClass.Melee ? string.Empty : $"sfx.weapon.{name}.reload";
            w.MuzzleFlashFxId = w.Class == WeaponClass.Melee ? string.Empty : "fx.muzzle." + name;
            w.TracerFxId = w.Class == WeaponClass.Melee ? string.Empty : "fx.tracer.default";
            w.ImpactFxId = "fx.impact.default";
        }

        private static void Pistol(WeaponDefinition w, string ammo, int rpm, int damage, int magazine, int tactical, int empty)
        {
            w.Class = WeaponClass.Pistol;
            w.Slot = WeaponSlot.Sidearm;
            w.FireModes = FireModeFlags.Semi;
            w.DefaultFireMode = FireMode.Semi;
            w.Rpm = rpm;
            w.DamageCentiHp = damage;
            w.ArmorPenetrationPermille = 100;
            w.MaxRangeCm = 10000;
            w.AmmoId = ammo;
            w.MagazineSize = magazine;
            w.ReloadTacticalMs = tactical;
            w.ReloadEmptyMs = empty;
            w.EquipMs = 400;
            w.HolsterMs = 300;
        }

        private static void Rifle(WeaponDefinition w, string ammo, int rpm, int damage, int tactical, int empty, int penetration)
        {
            w.Class = WeaponClass.AssaultRifle;
            w.Slot = WeaponSlot.Primary;
            w.DefaultFireMode = FireMode.Auto;
            w.Rpm = rpm;
            w.DamageCentiHp = damage;
            w.ArmorPenetrationPermille = penetration;
            w.MaxRangeCm = 30000;
            w.AmmoId = ammo;
            w.MagazineSize = 30;
            w.ReloadTacticalMs = tactical;
            w.ReloadEmptyMs = empty;
            w.EquipMs = 800;
            w.HolsterMs = 600;
        }

        // True aim (owner decision, 2026-12-16): a gun with one bullet has no random spread, so every shot goes to the
        // crosshair; the recoil pattern, which the camera shows, is the only thing to control. Pellets keep their cone.
        private static void Spread(WeaponDefinition w, int hip, int ads, int moving, int bloomPerShot, int bloomMax)
        {
            w.SpreadHipMillideg = hip;
            w.SpreadAdsMillideg = ads;
            w.SpreadMovingMillidegPerMps = moving;
            w.BloomPerShotMillideg = bloomPerShot;
            w.BloomMaxMillideg = bloomMax;
        }
    }
}
