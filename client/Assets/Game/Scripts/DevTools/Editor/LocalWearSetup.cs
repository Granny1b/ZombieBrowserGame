using System.Collections.Generic;
using Game.Net.FishNet.Editor;
using Game.Core;
using Game.Player;
using Game.Weapons;
using UnityEditor;
using UnityEngine;

namespace Game.DevTools.Editor
{
    /// <summary>
    /// Maps what the player can wear to the artist's local pieces for the Hunter (ADR 028): one <see cref="WearSet"/> in the
    /// git-ignored registry override. Found by name in the pack's folder; nothing committed refers to them, and without them
    /// the character keeps the look it is built with. The pieces fit <see cref="BodyName"/> only.
    /// Batch: <c>-executeMethod Game.DevTools.Editor.LocalWearSetup.CreateFromCommandLine</c>.
    /// </summary>
    public sealed class LocalWearSetup : ILocalLook
    {
        public const string SetPath = LocalAssetRegistrySetup.LocalFolder + "/Characters/wear.character.player.asset";
        private const string MovesPath = LocalAssetRegistrySetup.LocalFolder + "/Characters/moves.character.player.asset";
        private const string Pack = "GrandZ", BodyName = "SM_Chr_Hunter_Male_01";
        private const string Tag = "[Local Wear]";

        [MenuItem("Tools/Setup/Add Worn Gear", priority = 7)]
        public static void CreateFromMenu() => EditorTaskRunner.Run("Add Worn Gear", () => LocalAssetRegistrySetup.Apply(new LocalWearSetup()));

        /// <summary>Batch-mode entry point.</summary>
        public static void CreateFromCommandLine() => CreateFromMenu();

        public void AddTo(AssetRegistry registry)
        {
            if (!registry.TryGet(AssetRegistry.PlayerCharacterId, out var character) || character.Prefab == null)
            {
                Debug.LogWarning($"{Tag} no local player character: nothing to dress.");
                return;
            }

            var body = character.Prefab.GetComponentInChildren<SkinnedMeshRenderer>(true);
            if (body == null || body.sharedMesh == null || body.sharedMesh.name != BodyName)
            {
                Debug.LogWarning($"{Tag} the pieces fit {BodyName}, not {(body != null && body.sharedMesh != null ? body.sharedMesh.name : "this character")}: left alone.");
                return;
            }

            var pieces = new List<WearSet.Piece>();
            void Hang(string item, string whole, string broken, HumanBodyBones bone, bool hidesHat)
            {
                var prefab = Prefab(whole);
                if (prefab != null)
                {
                    pieces.Add(new WearSet.Piece { ItemId = item, Prefab = prefab, Broken = broken != null ? Prefab(broken) : null, Bone = bone, HidesHat = hidesHat });
                }
            }

            Hang("helmet.combat", "Helmet_Combat_Intact", "Helmet_Combat_Broken", HumanBodyBones.Head, true);
            Hang("backpack.small", "FittedBack_Small", null, HumanBodyBones.UpperChest, false);
            Hang("backpack.medium", "FittedBack_Medium", null, HumanBodyBones.UpperChest, false);
            Hang("backpack.large", "FittedBack_Large", null, HumanBodyBones.UpperChest, false);
            var vest = Body("Hunter_VestLight_Intact", body.sharedMesh, body.sharedMaterials);
            if (vest != null)
            {
                pieces.Add(new WearSet.Piece { ItemId = "armor.vest_light", Body = vest, BrokenBody = Body("Hunter_VestLight_Broken", body.sharedMesh, body.sharedMaterials) });
            }

            if (pieces.Count == 0)
            {
                Debug.LogWarning($"{Tag} no pieces in the {Pack} folder of this PC: the character keeps its own look.");
                return;
            }

            var set = AssetDatabase.LoadAssetAtPath<WearSet>(SetPath);
            if (set == null)
            {
                LocalAssetRegistrySetup.EnsureFolder(LocalAssetRegistrySetup.LocalFolder + "/Characters");
                set = ScriptableObject.CreateInstance<WearSet>();
                AssetDatabase.CreateAsset(set, SetPath);
            }

            set.Pieces = pieces.ToArray();
            set.Harness = Prefab("FittedBack_Harness");
            set.Holster = Prefab("DropLeg");
            set.FitsBody = body.sharedMesh;
            set.OwnBody = Slim(body.sharedMesh, body.sharedMaterials);
            set.StockPack = new[] { "SM_Chr_Attach_Backpack_01 (1)", "SM_Chr_Attach_Bedroll_01" };
            set.StockHat = new[] { "SM_Chr_Attach_Hunter_Male_Hat_01" };
            EditorUtility.SetDirty(set);
            registry.Set(new AssetRegistry.Entry { Id = WearSet.IdOf(AssetRegistry.PlayerCharacterId), Data = set, Scale = 1f });
            AddMoves(registry);
            Debug.Log($"{Tag} {pieces.Count} pieces, harness {(set.Harness != null ? "yes" : "no")}, holster {(set.Holster != null ? "yes" : "no")} (local only)");
        }

        /// <summary>
        /// Found by trying some hundred ways against the animation review's own measurements (weapon in body, joints, jerks,
        /// fingers), for the carbine and for the sniper with its longer stock, with helmet, vest and large backpack.
        /// </summary>
        private static readonly TransferSet.LongGunWay RifleWay = new TransferSet.LongGunWay
        {
            Swing = new Vector3(38.9f, -44.9f, 0f), SwingShift = new Vector3(0f, -0.059f, 0.206f), SwingFrom = 0.264f, SwingTop = 0.767f, SwingTo = 1.036f,
            Lift = new Vector3(-21.8f, -20.4f, 0f), LiftShift = new Vector3(0.023f, 0.086f, 0f), LiftRoll = -46.6f,
            HandTurn = -67.2f, HandTurnMore = 20.1f, StockAhead = 0.15f, ElbowOut = 3.89f, Elbow = new Vector3(0f, 0.648f, -0.253f),
        };

        private static readonly TransferSet.LongGunWay SniperWay = new TransferSet.LongGunWay
        {
            Swing = new Vector3(36.9f, -56.2f, 0f), SwingShift = new Vector3(0f, -0.061f, 0.364f), SwingFrom = 0.234f, SwingTop = 0.785f, SwingTo = 1.042f,
            Lift = new Vector3(-16f, -47.5f, 0f), LiftShift = new Vector3(0.085f, -0.07f, 0f), LiftRoll = -68.8f,
            HandTurn = -45.1f, HandTurnMore = -3.1f, StockAhead = 0.036f, ElbowOut = 5.39f, Elbow = new Vector3(0f, 0.275f, 0.057f),
        };

        /// <summary>One move as the artist exports it.</summary>
        [System.Serializable]
        private sealed class Take
        {
            public TransferSet.Key[] keys;
        }

        /// <summary>How the weapons come off the body and go back on it: the artist's paths, in one asset.</summary>
        private static void AddMoves(AssetRegistry registry)
        {
            var weapons = new List<TransferSet.Moves>();
            var visuals = AssetDatabase.LoadAssetAtPath<WeaponVisualDefinition>(NetSceneSetup.WeaponVisualsPath);
            foreach (var id in StarterWeaponsGenerator.WeaponIds)
            {
                var name = id.Substring(id.IndexOf('.') + 1);
                var draw = Keys(name + "_Draw");
                var holster = Keys(name + "_Holster");
                if (draw != null && holster != null)
                {
                    Join(draw, name);
                    Join(holster, name);
                    var moves = new TransferSet.Moves
                    {
                        ModelId = id, Draw = draw, Holster = holster, CrouchLift = name == "sniper_bolt" ? 0.115f : 0.04f,
                        Stock = name == "sniper_bolt" ? new Vector3(0f, -0.007f, -0.35f) : new Vector3(0f, 0.08f, name == "shotgun_pump" ? -0.087f : -0.32f),
                        ServiceOffset = name == "ar_carbine" ? new Vector3(0f, 0f, 0.024f) : name == "sniper_bolt" ? new Vector3(-0.067f, -0.037f, -0.048f)
                            : name == "pistol_heavy" ? new Vector3(-0.025f, 0.012f, -0.026f) : Vector3.zero,
                        ServiceRoll = name == "ar_battle" ? -5f : name == "shotgun_pump" ? 8f : 0f,
                        LeverOffset = name == "ar_carbine" ? new Vector3(0f, 0f, 0.116f) : Vector3.zero,
                    };
                    var side = name.StartsWith("pistol");
                    moves.Ease = side ? 0f : 0.2f;
                    moves.Way = side || name.StartsWith("melee") ? default : name == "sniper_bolt" ? SniperWay : RifleWay;
                    if (WeaponSupportFits.All.TryGetValue(moves.ModelId, out var support))
                    {
                        (moves.HasSupport, moves.SupportPosition, moves.SupportEuler, moves.SupportShape) = (true, support.Position, support.Euler, support.Shape);
                    }

                    Measure(moves, visuals, registry);
                    weapons.Add(moves);
                }
            }

            if (weapons.Count == 0)
            {
                Debug.LogWarning($"{Tag} no draw and holster moves on this PC: the weapons move as without the art.");
                return;
            }

            var set = AssetDatabase.LoadAssetAtPath<TransferSet>(MovesPath);
            if (set == null)
            {
                set = ScriptableObject.CreateInstance<TransferSet>();
                AssetDatabase.CreateAsset(set, MovesPath);
            }

            set.Weapons = weapons.ToArray();
            EditorUtility.SetDirty(set);
            registry.Set(new AssetRegistry.Entry { Id = TransferSet.IdOf(AssetRegistry.PlayerCharacterId), Data = set, Scale = 1f });
            Debug.Log($"{Tag} draw and holster moves of {weapons.Count} weapons (local only)");
        }

        /// <summary>The second hand takes its time: the artist's joins the weapon in a sixth of a second.</summary>
        private static void Join(TransferSet.Key[] keys, string name)
        {
            var right = name.StartsWith("ar_") || name.StartsWith("shotgun") || name.StartsWith("sniper");
            var from = (TransferSet.Key[])keys.Clone();
            for (var i = 0; i < keys.Length; i++)
            {
                float total = 0f, contact = 0f, close = 0f, reach = 0f;
                for (var j = -5; j <= 5; j++)
                {
                    var k = from[Mathf.Clamp(i + j, 0, from.Length - 1)];
                    var share = Mathf.Exp(-j * j / 8f);
                    total += share;
                    contact += share * (right ? k.contactR : k.contactL);
                    close += share * (right ? k.closeR : k.closeL);
                    reach += share * (right ? k.reachR : k.reachL);
                }

                if (right)
                {
                    (keys[i].contactR, keys[i].closeR, keys[i].reachR) = (contact / total, close / total, reach / total);
                }
                else
                {
                    (keys[i].contactL, keys[i].closeL, keys[i].reachL) = (contact / total, close / total, reach / total);
                }
            }
        }

        /// <summary>How thick the weapon is where the hand holds it that takes it off the body: it turns about that part on the way.</summary>
        private static void Measure(TransferSet.Moves moves, WeaponVisualDefinition visuals, AssetRegistry registry)
        {
            const int Steps = 24;
            const float Most = 0.07f;
            var model = AssetRegistry.Resolve(moves.ModelId, registry)?.Prefab;
            if (model == null || visuals == null || !visuals.TryFind(moves.ModelId, model.name, out var entry) || entry.Hold == WeaponHold.Pistol)
            {
                return; // a pistol's grip is held one way only
            }

            if (System.Array.Exists(model.GetComponentsInChildren<MeshFilter>(false), f => f.sharedMesh == null))
            {
                // Made anew in this same run and loaded before its meshes were there: read it again.
                var path = AssetDatabase.GetAssetPath(model);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
                model = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            }

            var axe = entry.Hold == WeaponHold.TwoHandedMelee;
            var at = axe ? entry.GripPosition : entry.SupportHandPosition;
            var inward = Quaternion.Euler(axe ? entry.GripEuler : entry.SupportHandEuler) * Vector3.down;
            inward = new Vector3(inward.x, inward.y, 0f).normalized;
            var sides = new List<Vector3>();
            var root = Matrix4x4.TRS(model.transform.position, model.transform.rotation, Vector3.one).inverse;
            foreach (var filter in model.GetComponentsInChildren<MeshFilter>(false))
            {
                if (filter.sharedMesh == null)
                {
                    continue;
                }

                var to = root * filter.transform.localToWorldMatrix;
                var vertices = filter.sharedMesh.vertices;
                foreach (var i in filter.sharedMesh.triangles)
                {
                    sides.Add(to.MultiplyPoint3x4(vertices[i]));
                }
            }

            var near = Hit(sides, at - inward * 0.02f, inward, Most, false);
            var far = near < Most ? Hit(sides, at - inward * 0.02f, inward, near + Most, true) : near;
            if (near >= Most || far - near < 0.01f)
            {
                Debug.LogWarning($"{Tag} {moves.ModelId}: nothing to hold at {at}, the hand keeps its grip on the way.");
                return;
            }

            var middle = at + inward * ((near + far) * 0.5f - 0.02f);
            var raw = new float[Steps];
            for (var i = 0; i < Steps; i++)
            {
                var angle = i * 2f * Mathf.PI / Steps;
                var out2 = new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0f);
                foreach (var z in new[] { -0.03f, 0f, 0.03f })
                {
                    var r = Hit(sides, middle + Vector3.forward * z, out2, Most, false);
                    raw[i] = Mathf.Max(raw[i], r < Most ? r : 0f);
                }
            }

            moves.GripMiddle = middle;
            moves.Girth = new float[Steps];
            for (var i = 0; i < Steps; i++)
            {
                moves.Girth[i] = Mathf.Max(raw[i], (raw[(i + 1) % Steps] + raw[(i + Steps - 1) % Steps]) * 0.5f);
            }

            Debug.Log($"{Tag} {moves.ModelId}: held part {(far - near) * 1000f:0} mm thick, {Mathf.Min(moves.Girth) * 1000f:0}..{Mathf.Max(moves.Girth) * 1000f:0} mm from its middle");
        }

        /// <summary>From a point along a line to the first (or last) side of the triangles, at most <paramref name="most"/> metres.</summary>
        private static float Hit(List<Vector3> triangles, Vector3 from, Vector3 along, float most, bool last)
        {
            var best = last ? 0f : most;
            for (var i = 0; i < triangles.Count; i += 3)
            {
                var a = triangles[i];
                var ab = triangles[i + 1] - a;
                var ac = triangles[i + 2] - a;
                var cross = Vector3.Cross(along, ac);
                var det = Vector3.Dot(ab, cross);
                if (Mathf.Abs(det) < 1e-12f)
                {
                    continue;
                }

                var off = from - a;
                var u = Vector3.Dot(off, cross) / det;
                var over = Vector3.Cross(off, ab);
                var v = Vector3.Dot(along, over) / det;
                var t = Vector3.Dot(ac, over) / det;
                if (u >= 0f && v >= 0f && u + v <= 1f && t > 0.003f && t < most)
                {
                    best = last ? Mathf.Max(best, t) : Mathf.Min(best, t);
                }
            }

            return best;
        }

        private static TransferSet.Key[] Keys(string name)
        {
            var text = LocalAssetRegistrySetup.FindByName<TextAsset>(name, "t:TextAsset", ".json", Pack);
            var keys = text != null ? JsonUtility.FromJson<Take>(text.text).keys : null;
            return keys != null && keys.Length > 1 ? keys : null;
        }

        private static GameObject Prefab(string name)
        {
            var prefab = LocalAssetRegistrySetup.FindByName<GameObject>(name, "t:Prefab", ".prefab", Pack);
            if (prefab == null)
            {
                Debug.LogWarning($"{Tag} no {name} on this PC.");
            }

            return prefab;
        }

        /// <summary>A body mesh to wear: it must have the bones of the character's own.</summary>
        private static Mesh Body(string name, Mesh own, Material[] materials)
        {
            var mesh = LocalAssetRegistrySetup.FindByName<Mesh>(name, "t:Mesh", ".asset", Pack);
            if (mesh == null || mesh.bindposes.Length != own.bindposes.Length)
            {
                Debug.LogWarning(mesh == null ? $"{Tag} no {name} on this PC." : $"{Tag} {name} has {mesh.bindposes.Length} bones, the character {own.bindposes.Length}: not used.");
                return null;
            }

            return Slim(mesh, materials);
        }

        private static int Bytes(Mesh mesh)
        {
            var sum = 0;
            for (var i = 0; i < mesh.vertexBufferCount; i++)
            {
                sum += mesh.GetVertexBufferStride(i);
            }

            return sum;
        }

        /// <summary>The local copy the game wears; the artist's own file stays as it is.</summary>
        private static Mesh Slim(Mesh source, Material[] materials)
        {
            var path = $"{LocalAssetRegistrySetup.LocalFolder}/Characters/slim.{source.name}.asset";
            var slim = SlimMesh.Of(source, SlimMesh.NeedsTangents(source, materials));
            Debug.Log($"{Tag} {source.name}: {Bytes(source)} bytes a vertex, now {Bytes(slim)}");
            var old = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if (old == null)
            {
                AssetDatabase.CreateAsset(slim, path);
                return slim;
            }

            EditorUtility.CopySerialized(slim, old); // the same asset again: what refers to it stays
            Object.DestroyImmediate(slim);
            EditorUtility.SetDirty(old);
            return old;
        }
    }
}
