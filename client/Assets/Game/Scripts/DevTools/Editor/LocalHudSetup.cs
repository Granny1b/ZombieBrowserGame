using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.Core;
using Game.UI;
using Game.Weapons;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;
using Object = UnityEngine.Object;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Game.ModelManager.Editor")]

namespace Game.DevTools.Editor
{
    /// <summary>
    /// Maps the owner's Field Kit HUD art in the git-ignored local registry override (<see cref="HudSkinIds.FieldKit"/> and
    /// the starter weapons' <c>icon.weapon.*</c> ids), so <see cref="GameHud"/> uses it on this PC. Writes only under
    /// <see cref="HudFolder"/>: a copy of the art prefab without the parts the game does not bind
    /// (<see cref="FieldKitView.Strip"/>; their pictures then stay out of the WebGL download) and one small UI prefab per
    /// weapon and item icon. The art is found by name in the paid folders; nothing committed references it, and the dedicated
    /// server build moves the override aside as for the character (<see cref="LocalAssetBuildRules"/>). Run it again after
    /// the art prefab changed. <c>Tools &gt; Setup &gt; Create Local Asset Registry</c> runs it too.
    /// A weapon made in the Weapon Creator is not in the tables below: its icon is the pack's own picture of its model, or a
    /// picture taken of the model (<see cref="MakeIcon"/>), or one the owner chose (<see cref="SetIcon(string, string)"/>).
    /// </summary>
    public static class LocalHudSetup
    {
        public const string HudFolder = LocalAssetRegistrySetup.LocalFolder + "/Hud";

        /// <summary>The art prefab's name (looked up under the paid folders).</summary>
        public const string FieldKitPrefabName = "HUD_FieldKit";

        /// <summary>Icon id -> sprite name in Synty Interface Apocalypse HUD (names only, looked up locally).</summary>
        public static readonly (string IconId, string Sprite)[] WeaponIcons =
        {
            ("icon.weapon.ar_carbine", "ICON_SM_Wep_AssaultRifle_03"),
            ("icon.weapon.ar_battle", "ICON_SM_Wep_AssaultRifle_01"),
            ("icon.weapon.pistol_light", "ICON_SM_Wep_Pistol_01"),
            ("icon.weapon.pistol_heavy", "ICON_SM_Wep_Pistol_Heavy_01"),
            ("icon.weapon.shotgun_pump", "ICON_SM_Wep_Shotgun_01_Heist"),
            ("icon.weapon.sniper_bolt", "ICON_SM_Wep_HuntingRifle_01"),
            ("icon.weapon.melee_fireaxe", "ICON_SM_Wep_FireAxe_01"),
        };

        /// <summary>The same for the items that are not weapons. Each has its own picture: the quick keys and the inventory show only it.</summary>
        public static readonly (string IconId, string Sprite)[] ItemIcons =
        {
            ("icon.ammo.9mm", "ICON_SM_Wep_Pistol_Ammo_Box_01"),
            ("icon.ammo.45acp", "ICON_SM_Item_Ammo_9mm_Open_01"),
            ("icon.ammo.12g", "ICON_SM_Wep_Shotgun_Ammo_Box_01"),
            ("icon.ammo.556", "ICON_SM_Prop_Ammo_Box_01"),
            ("icon.ammo.762", "ICON_SM_Prop_AmmoBox_04"),
            ("icon.backpack.small", "ICON_SM_Chr_Attach_Backpack_Small_01"),
            ("icon.backpack.medium", "ICON_SM_Chr_Attach_Backpack_01"),
            ("icon.backpack.large", "ICON_SM_Chr_Attach_Backpack_Large_01"),
            ("icon.armor.vest_light", "ICON_SM_PickUp_Armor_01"),
            ("icon.helmet.combat", "ICON_SM_Char_Attach_Helmet_01"),
            ("icon.med.bandage", "ICON_SM_Item_HealthKit_01"),
            ("icon.food.beans", "ICON_SM_Item_Can_04"),
            ("icon.med.medkit", "ICON_SM_Item_Pills_01"), // the pack has one first-aid kit, and the bandage has it
            ("icon.drink.water", "ICON_SM_Item_Drink_Bottle_02"),
        };

        /// <summary>Icons are drawn about 100 pixels large: a small copy saves most of the download and the memory.</summary>
        private const int IconPixels = 256;

        private const string Tag = "[Local HUD]";

        [MenuItem("Tools/Setup/Add Field Kit HUD To Local Registry", priority = 5)]
        public static void CreateFromMenu() => EditorTaskRunner.Run("Add Field Kit HUD", Create);

        /// <summary>Batch-mode entry point.</summary>
        public static void CreateFromCommandLine() => EditorTaskRunner.Run("Add Field Kit HUD", Create);

        private static void Create()
        {
            if (!AddTo(LoadRegistry()))
            {
                throw new InvalidOperationException(
                    $"No usable {FieldKitPrefabName}.prefab under {string.Join(", ", LocalAssetBuildRules.PaidAssetRoots)} (see the warnings above).");
            }
        }

        private static AssetRegistry LoadRegistry()
        {
            LocalAssetBuildRules.RestoreAfterServerBuild();
            LocalAssetRegistrySetup.EnsureFolder(LocalAssetRegistrySetup.ResourcesFolder);
            var registry = AssetDatabase.LoadAssetAtPath<AssetRegistry>(LocalAssetRegistrySetup.RegistryPath);
            if (registry == null)
            {
                registry = ScriptableObject.CreateInstance<AssetRegistry>();
                AssetDatabase.CreateAsset(registry, LocalAssetRegistrySetup.RegistryPath);
            }

            return registry;
        }

        /// <summary>Adds or refreshes the HUD entries; false (with a warning) when the art is missing or does not fit.</summary>
        internal static bool AddTo(AssetRegistry registry)
        {
            var source = LocalAssetRegistrySetup.FindByName<GameObject>(FieldKitPrefabName, "t:Prefab", ".prefab");
            if (source == null)
            {
                Debug.LogWarning($"{Tag} {FieldKitPrefabName}.prefab is not on this PC: {WithoutNewKit(registry)}.");
                return false;
            }

            var problem = FieldKitView.Problem(source.transform);
            if (problem != null)
            {
                Debug.LogWarning($"{Tag} {AssetDatabase.GetAssetPath(source)}: {problem}; {WithoutNewKit(registry)}.");
                return false;
            }

            LocalAssetRegistrySetup.EnsureFolder(HudFolder);
            Set(registry, HudSkinIds.FieldKit, SaveStrippedCopy(source));

            var missing = new List<string>();
            var icons = WeaponIcons.Concat(ItemIcons).ToArray();
            foreach (var (iconId, spriteName) in icons)
            {
                var sprite = LocalAssetRegistrySetup.FindByName<Sprite>(spriteName, "t:Sprite", ".png");
                if (sprite == null)
                {
                    missing.Add(spriteName);
                    continue;
                }

                Set(registry, iconId, SaveIcon(iconId, SmallCopy(iconId, sprite, false)));
            }

            AddIconsOfOwnWeapons(registry);
            AddIconsOfParts(registry);
            SaveRegistry(registry);
            Debug.Log($"{Tag} {LocalAssetRegistrySetup.RegistryPath}: {HudSkinIds.FieldKit} -> {source.name} (stripped copy in {HudFolder}), " +
                      $"{icons.Length - missing.Count} of {icons.Length} item icons" +
                      (missing.Count > 0 ? $"; not found: {string.Join(", ", missing)}" : string.Empty) + ". All of it is git-ignored.");
            return true;
        }

        /// <summary>
        /// The icons of catalog weapons that are not in the tables. One that is there stays: it may be a picture the owner
        /// chose, which cannot be made again.
        /// </summary>
        private static void AddIconsOfOwnWeapons(AssetRegistry registry)
        {
            var catalog = AssetDatabase.LoadAssetAtPath<WeaponCatalog>(StarterWeaponsGenerator.CatalogPath);
            foreach (var weapon in catalog != null ? catalog.Weapons : Array.Empty<WeaponDefinition>())
            {
                if (weapon == null || string.IsNullOrEmpty(weapon.IconId) || Array.Exists(WeaponIcons, i => i.IconId == weapon.IconId) ||
                    registry.TryGet(weapon.IconId, out var entry) && entry.Prefab != null)
                {
                    continue;
                }

                var problem = Try(() => AddIcon(registry, weapon.IconId, weapon.ModelId));
                if (problem != null)
                {
                    Debug.LogWarning($"{Tag} {weapon.IconId}: {problem}");
                }
            }
        }

        /// <summary>
        /// The icons of the weapon parts (ADR 034), from their models: the packs have no pictures of them. Made anew every time,
        /// except one the owner chose.
        /// </summary>
        private static void AddIconsOfParts(AssetRegistry registry)
        {
            var catalog = AttachmentCatalog.Load();
            foreach (var part in catalog != null ? catalog.Attachments : Array.Empty<AttachmentDefinition>())
            {
                if (part == null || catalog.Visuals == null || registry.TryGet(part.IconId, out var entry) && entry.Prefab != null &&
                    AssetImporter.GetAtPath(IconPath(part.IconId)) is { userData: Chosen })
                {
                    continue;
                }

                var problem = Try(() => AddIconOfPart(registry, catalog, part));
                if (problem != null)
                {
                    Debug.LogWarning($"{Tag} {part.IconId}: {problem}");
                }
            }
        }

        private static string AddIconOfPart(AssetRegistry registry, AttachmentCatalog catalog, AttachmentDefinition part)
        {
            var model = catalog.Visuals != null ? Array.Find(catalog.Visuals.Models, m => m.ModelId == part.ModelId) : default;
            return string.IsNullOrEmpty(model.PrefabName)
                ? "This part has no model to make a picture of."
                : AddIcon(registry, part.IconId, model.PrefabName, model.PackName);
        }

        /// <summary>Makes the icon of a weapon part from its model again. Returns null when it worked, else why not, in plain words.</summary>
        public static string MakeIconOfPart(AttachmentDefinition part) =>
            Change(part.IconId, registry => AddIconOfPart(registry, AttachmentCatalog.Load(), part));

        /// <summary>
        /// Uses a picture from the project as an icon. Returns null when it worked, else why not, in plain words. The icons in the
        /// tables above cannot be changed: give the weapon its own icon id first (<see cref="WeaponModelSetup.OwnIconId"/>).
        /// </summary>
        public static string SetIcon(string iconId, Sprite sprite) => sprite == null
            ? "Choose a picture first."
            : Change(iconId, registry =>
            {
                Set(registry, iconId, SaveIcon(iconId, SmallCopy(iconId, sprite, true)));
                return null;
            });

        /// <summary>The same with a PNG file from anywhere on this computer.</summary>
        public static string SetIcon(string iconId, string pngPath) => !File.Exists(pngPath)
            ? "This picture is not there any more."
            : !string.Equals(Path.GetExtension(pngPath), ".png", StringComparison.OrdinalIgnoreCase)
                ? "The picture must be a PNG file."
                : Change(iconId, registry =>
                {
                    var png = File.ReadAllBytes(pngPath);
                    if (!CanRead(png))
                    {
                        return "Unity cannot read this picture.";
                    }

                    Set(registry, iconId, SaveIcon(iconId, SaveSprite(iconId, png, true)));
                    return null;
                });

        /// <summary>The setup draws this icon from the tables above; it does not belong to one weapon alone.</summary>
        public static bool IsFixedIcon(string iconId) => WeaponIcons.Concat(ItemIcons).Any(i => i.IconId == iconId);

        /// <summary>
        /// Makes an icon from a picture of the packs beside the ones in the tables, and returns it for the caller to put in the
        /// registry (the Model Manager's choices). <paramref name="name"/> is the name of its files.
        /// </summary>
        public static GameObject MakeSpareIcon(string name, Sprite sprite) => SaveIcon(name, SmallCopy(name, sprite, true));

        /// <summary>The file <see cref="MakeSpareIcon"/> makes.</summary>
        public static string SpareIconPath(string name) => $"{HudFolder}/{name}.prefab";

        private static bool CanRead(byte[] png)
        {
            var picture = new Texture2D(2, 2);
            try
            {
                return picture.LoadImage(png);
            }
            finally
            {
                Object.DestroyImmediate(picture);
            }
        }

        /// <summary>
        /// Makes the icon of a weapon from its model: the pack's own picture of it when there is one, else a new picture.
        /// Returns null when it worked, else why not, in plain words; then the icon stays as it was.
        /// </summary>
        public static string MakeIcon(string iconId, string modelId) => Change(iconId, registry => AddIcon(registry, iconId, modelId));

        /// <summary>This PC has a picture for the icon.</summary>
        public static bool HasIcon(string iconId)
        {
            var registry = AssetDatabase.LoadAssetAtPath<AssetRegistry>(LocalAssetRegistrySetup.RegistryPath);
            return registry != null && registry.TryGet(iconId, out var entry) && entry.Prefab != null;
        }

        /// <summary>The icon is a picture the owner chose, which cannot be made again.</summary>
        public static bool IsChosen(string iconId) =>
            HasIcon(iconId) && AssetImporter.GetAtPath(IconPath(iconId)) is { userData: Chosen };

        private static string Change(string iconId, Func<AssetRegistry, string> change) => Try(() =>
        {
            if (IsFixedIcon(iconId))
            {
                return "This icon belongs to another weapon or item. Give this weapon its own icon first.";
            }

            var registry = LoadRegistry();
            var problem = change(registry);
            SaveRegistry(registry);
            return problem;
        });

        private static string Try(Func<string> action)
        {
            try
            {
                return action();
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                return e.Message;
            }
        }

        private static string AddIcon(AssetRegistry registry, string iconId, string modelId)
        {
            var entry = Array.Find(WeaponVisualsGenerator.Ensure().Entries, e => e.ModelId == modelId && !string.IsNullOrEmpty(e.PrefabName));
            if (string.IsNullOrEmpty(entry.PrefabName))
            {
                return "The weapon has no model to make a picture of.";
            }

            return AddIcon(registry, iconId, entry.PrefabName, entry.PackName);
        }

        private static string AddIcon(AssetRegistry registry, string iconId, string prefabName, string packName)
        {
            var sprite = FindIconSprite(prefabName, packName);
            if (sprite != null)
            {
                Set(registry, iconId, SaveIcon(iconId, SmallCopy(iconId, sprite, false)));
                return null;
            }

            var model = LocalAssetRegistrySetup.FindByName<GameObject>(prefabName, "t:Prefab", ".prefab", packName);
            if (model == null)
            {
                return $"The model {prefabName} is not on this computer.";
            }

            var png = RenderIcon(model);
            if (png == null)
            {
                return "Unity has no graphics now, so no picture of the model could be made.";
            }

            Set(registry, iconId, SaveIcon(iconId, SaveSprite(iconId, png, false)));
            return null;
        }

        /// <summary>
        /// The HUD pack's picture of a weapon prefab, or null. The pictures are named after the prefab; where two packs have a
        /// prefab of the same name, the picture says which one it shows by an ending, or it is the Apocalypse one.
        /// </summary>
        private static Sprite FindIconSprite(string prefabName, string pack)
        {
            var names = new List<string>();
            if (pack == "PolygonMilitary")
            {
                names.Add($"ICON_{prefabName}_Mil");
            }

            var only = LocalAssetRegistrySetup.PathsByName(prefabName, "t:Prefab", ".prefab").Select(LocalAssetRegistrySetup.PackOf).Distinct().Count() < 2;
            if (string.IsNullOrEmpty(pack) || pack == "PolygonApocalypse")
            {
                names.Add($"ICON_{prefabName}_Apoc");
                only = true;
            }

            if (only)
            {
                names.Add($"ICON_{prefabName}");
            }

            return names.Select(n => LocalAssetRegistrySetup.FindByName<Sprite>(n, "t:Sprite", ".png")).FirstOrDefault(s => s != null);
        }

        /// <summary>
        /// Four times the size of an icon: making it smaller gives the smooth edges. The picture must not have MSAA, because URP
        /// cannot copy the depth of a preview into such a target and then draws nothing.
        /// </summary>
        private const int PicturePixels = 1024;

        /// <summary>How far the weapon points up in its picture, as in the HUD pack's pictures.</summary>
        private const float PictureTilt = 40f;

        /// <summary>
        /// Takes a picture of a weapon prefab as the HUD pack's own are: from the right side, the muzzle up to the right, nothing
        /// behind it. Draws in its own scene, never in the open one. PNG bytes, or null when Unity runs without graphics. Throws
        /// when the picture came out wrong.
        /// </summary>
        public static byte[] RenderIcon(GameObject prefab)
        {
            var picture = Photograph(prefab, PicturePixels);
            if (picture == null)
            {
                return null;
            }

            var png = picture.EncodeToPNG();
            Object.DestroyImmediate(picture);
            return png;
        }

        /// <summary>The same as a texture of <paramref name="pixels"/> wide and high, which belongs to the caller.</summary>
        public static Texture2D Photograph(GameObject prefab, int pixels)
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            {
                return null;
            }

            var preview = new PreviewRenderUtility();
            var target = new RenderTexture(pixels, pixels, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var picture = new Texture2D(pixels, pixels, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            var isDone = false;
            try
            {
                var model = preview.InstantiatePrefabInScene(prefab).transform;
                model.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                foreach (var cover in LocalWeaponSetup.LeftOut(model, null))
                {
                    cover.gameObject.SetActive(false);
                }

                Aim(preview.camera, LocalWeaponSetup.Corners(model, Matrix4x4.identity, new List<Transform>(), out _));
                preview.lights[0].intensity = 1.3f;
                preview.lights[0].transform.rotation = preview.camera.transform.rotation * Quaternion.Euler(40f, 30f, 0f);
                preview.lights[1].intensity = 0.5f;
                preview.lights[1].transform.rotation = preview.camera.transform.rotation * Quaternion.Euler(-20f, -60f, 0f);
                preview.ambientColor = new Color(0.42f, 0.42f, 0.42f);

                // The first picture inside a window can come out with only a corner drawn: then once more.
                var drawn = Cut();
                if (!IsPicture(drawn))
                {
                    drawn = Cut();
                }

                if (!IsPicture(drawn))
                {
                    throw new InvalidOperationException("The picture of the model came out empty.");
                }

                picture.SetPixels(drawn);
                picture.Apply();
                isDone = true;
                return picture;
            }
            finally
            {
                preview.camera.targetTexture = null;
                preview.Cleanup();
                Object.DestroyImmediate(target);
                if (!isDone)
                {
                    Object.DestroyImmediate(picture);
                }
            }

            // Once on black and once on white: what differs is how much shows through.
            Color[] Cut()
            {
                var onBlack = Draw(Color.black);
                var onWhite = Draw(Color.white);
                for (var i = 0; i < onBlack.Length; i++)
                {
                    Color black = onBlack[i].linear, white = onWhite[i].linear;
                    var alpha = Mathf.Clamp01(1f - (white.g - black.g));
                    var colour = alpha > 0.004f ? (black / alpha).gamma : Color.clear;
                    colour.a = alpha > 0.004f ? alpha : 0f;
                    onBlack[i] = colour;
                }

                return onBlack;
            }

            Color[] Draw(Color background)
            {
                preview.BeginPreview(new Rect(0f, 0f, pixels, pixels), GUIStyle.none);
                try
                {
                    preview.camera.backgroundColor = background;
                    preview.camera.targetTexture = target;
                    preview.Render(true, false);
                }
                finally
                {
                    preview.EndPreview();
                }

                var before = RenderTexture.active;
                RenderTexture.active = target;
                picture.ReadPixels(new Rect(0, 0, pixels, pixels), 0, 0);
                RenderTexture.active = before;
                return picture.GetPixels();
            }
        }

        /// <summary>
        /// Something is to be seen on a square picture, with nothing around it: <see cref="Aim"/> leaves a margin, so the edge is
        /// always empty. A drawing that failed is empty or has a black piece behind it.
        /// </summary>
        public static bool IsPicture(Color[] pixels)
        {
            var size = Mathf.RoundToInt(Mathf.Sqrt(pixels.Length));
            for (var i = 0; i < size; i++)
            {
                if (pixels[i].a > 0.5f || pixels[(size - 1) * size + i].a > 0.5f || pixels[i * size].a > 0.5f || pixels[i * size + size - 1].a > 0.5f)
                {
                    return false;
                }
            }

            return Array.Exists(pixels, p => p.a > 0.5f);
        }

        /// <summary>Puts the camera beside the model so that it fills the picture.</summary>
        private static void Aim(Camera camera, Vector3[] corners)
        {
            var bounds = GeometryUtility.CalculateBounds(corners, Matrix4x4.identity);
            // Guns lie along Z; some knives and swords stand along Y, and some of those are flat the other way.
            var standing = bounds.size.y > bounds.size.z;
            var along = standing ? Vector3.up : Vector3.forward;
            var isTurned = standing && bounds.size.x > bounds.size.z;
            var over = isTurned ? Vector3.left : standing ? Vector3.back : Vector3.up;
            var tilt = PictureTilt * Mathf.Deg2Rad;
            var rotation = Quaternion.LookRotation(isTurned ? Vector3.forward : Vector3.left, along * Mathf.Sin(tilt) + over * Mathf.Cos(tilt));
            var view = GeometryUtility.CalculateBounds(corners, Matrix4x4.Rotate(Quaternion.Inverse(rotation)));
            camera.transform.SetPositionAndRotation(rotation * new Vector3(view.center.x, view.center.y, view.min.z - 1f), rotation);
            camera.orthographic = true;
            camera.orthographicSize = Mathf.Max(view.extents.x, view.extents.y) / 0.95f;
            camera.aspect = 1f;
            camera.nearClipPlane = 0.1f;
            camera.farClipPlane = view.size.z + 2f;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.allowHDR = false;
        }

        private static string WithoutNewKit(AssetRegistry registry) =>
            registry.TryGet(HudSkinIds.FieldKit, out var entry) && entry.Prefab != null
                ? "the copy made earlier stays in use"
                : "the HUD stays plain";

        private static void Set(AssetRegistry registry, string id, GameObject prefab) =>
            registry.Set(new AssetRegistry.Entry { Id = id, Prefab = prefab, Scale = 1f });

        private static void SaveRegistry(AssetRegistry registry)
        {
            EditorUtility.SetDirty(registry);
            AssetDatabase.SaveAssets();
            AssetRegistry.ResetLocalOverrideCache();
        }

        private static GameObject SaveStrippedCopy(GameObject source)
        {
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(source);
            try
            {
                PrefabUtility.UnpackPrefabInstance(instance, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
                FieldKitView.Strip(instance);

                // The example items: the game puts its own weapon icons in these. The pictures of hunger, thirst and
                // bleeding (ADR 023) are also called Icon and stay.
                foreach (var image in instance.GetComponentsInChildren<Image>(true))
                {
                    if (image.name == "Icon" && IsItemPicture(image.transform))
                    {
                        image.sprite = null;
                        image.enabled = false;
                    }
                }

                foreach (var splash in instance.GetComponentsInChildren<RawImage>(true))
                {
                    if (splash.texture == null)
                    {
                        Debug.LogWarning($"{Tag} '{splash.name}' has lost its texture: the injury flash shows without it.");
                    }
                }

                return Save(instance, HudSkinIds.FieldKit);
            }
            finally
            {
                Object.DestroyImmediate(instance);
            }
        }

        /// <summary>The picture of a weapon slot or of the equipped weapon, which the game fills itself.</summary>
        public static bool IsItemPicture(Transform icon)
        {
            var holder = icon.parent;
            return holder != null && (holder.name == "Equipped" || holder.parent != null && holder.parent.name == "QuickSlots");
        }

        private static Sprite SmallCopy(string iconId, Sprite sprite, bool chosen)
        {
            var source = AssetDatabase.GetAssetPath(sprite);
            var path = IconPath(iconId);
            if (source == path)
            {
                return chosen ? ImportIcon(path, true) : sprite;
            }

            if (!string.Equals(Path.GetExtension(source), ".png", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("The picture must be a PNG file.");
            }

            MakeRoom(path);
            if (!AssetDatabase.CopyAsset(source, path))
            {
                throw new InvalidOperationException($"Could not copy {sprite.name} to {path}.");
            }

            return ImportIcon(path, chosen);
        }

        private static Sprite SaveSprite(string iconId, byte[] png, bool chosen)
        {
            var path = IconPath(iconId);
            MakeRoom(path);
            File.WriteAllBytes(path, png);
            AssetDatabase.ImportAsset(path);
            return ImportIcon(path, chosen);
        }

        private static string IconPath(string iconId) => $"{HudFolder}/Icons/{iconId}.png";

        /// <summary>The picture that was there goes to the recycle bin: the owner may have chosen it.</summary>
        private static void MakeRoom(string path)
        {
            LocalAssetRegistrySetup.EnsureFolder(HudFolder + "/Icons");
            if (File.Exists(path) && !AssetDatabase.MoveAssetToTrash(path))
            {
                throw new InvalidOperationException($"Could not replace {path}. Is it open in another program?");
            }
        }

        /// <summary>The mark of a picture the owner chose, kept with the file.</summary>
        private const string Chosen = "chosen";

        private static Sprite ImportIcon(string path, bool chosen)
        {
            if (!(AssetImporter.GetAtPath(path) is TextureImporter importer))
            {
                throw new InvalidOperationException($"{path} is not a picture Unity can read.");
            }

            importer.userData = chosen ? Chosen : string.Empty;
            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Single;
            importer.alphaIsTransparency = true;
            importer.maxTextureSize = IconPixels;
            importer.mipmapEnabled = true; // drawn smaller than it is
            foreach (var platform in new[] { "Standalone", "WebGL" })
            {
                var settings = importer.GetPlatformTextureSettings(platform);
                settings.maxTextureSize = IconPixels;
                importer.SetPlatformTextureSettings(settings);
            }

            importer.SaveAndReimport();
            return AssetDatabase.LoadAssetAtPath<Sprite>(path);
        }

        private static GameObject SaveIcon(string iconId, Sprite sprite)
        {
            var go = new GameObject(iconId, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            try
            {
                var image = go.GetComponent<Image>();
                image.sprite = sprite;
                image.preserveAspect = true;
                image.raycastTarget = false;
                return Save(go, iconId);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        private static GameObject Save(GameObject instance, string id)
        {
            var path = $"{HudFolder}/{id}.prefab";
            var prefab = PrefabUtility.SaveAsPrefabAsset(instance, path, out var saved);
            if (!saved || prefab == null)
            {
                throw new InvalidOperationException($"Could not save {path}.");
            }

            return prefab;
        }
    }
}
