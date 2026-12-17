using System.Text;
using Game.Net;
using Game.Net.Combat;
using Game.Weapons;
using UnityEditor;
using UnityEngine;

namespace Game.Zombies.Editor
{
    /// <summary>
    /// The dev tool for a zombie type: validation, hash, what the numbers mean in shots, and the hit capsules of a stance
    /// drawn in the Scene view at its pivot (red = head, yellow = torso, blue = arms, green = legs).
    /// </summary>
    [CustomEditor(typeof(ZombieDefinition))]
    public sealed class ZombieDefinitionEditor : UnityEditor.Editor
    {
        private static bool _draw = true;
        private static ZombieStance _stance;

        private ZombieCatalog _catalog;
        private WeaponCatalog _weapons;

        private void OnEnable()
        {
            SceneView.duringSceneGui += OnSceneGui;
            _catalog = Find<ZombieCatalog>();
            _weapons = Find<WeaponCatalog>();
        }

        private void OnDisable() => SceneView.duringSceneGui -= OnSceneGui;

        public override void OnInspectorGUI()
        {
            var definition = (ZombieDefinition)target;
            EditorGUILayout.HelpBox("Shared by server and clients: after a change, build both. " +
                                    $"Hash {StableHash.Format(definition.ComputeHash())}", MessageType.Info);
            foreach (var problem in definition.Validate())
            {
                EditorGUILayout.HelpBox(problem, MessageType.Error);
            }

            EditorGUI.BeginChangeCheck();
            _draw = EditorGUILayout.Toggle("Draw hit shapes in Scene view", _draw);
            _stance = (ZombieStance)EditorGUILayout.EnumPopup("Stance", _stance);
            DrawDefaultInspector();
            if (EditorGUI.EndChangeCheck())
            {
                SceneView.RepaintAll();
            }

            EditorGUILayout.HelpBox(WhereItAppears(definition, _catalog), MessageType.None);
            var s = definition.Settings;
            EditorGUILayout.LabelField("What it takes, weapon by weapon", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                (s.HelmetHits > 0 ? $"The helmet stops {s.HelmetHits} shot(s); the next one in the head kills.\n" : "No helmet: a shot in the head kills.\n") +
                (s.BodyArmorPermille > 0 ? $"The vest takes {s.BodyArmorPermille / 10f:0.#} % off hits on the torso, less for weapons that go through armor.\n" : "No vest.\n") +
                (s.OneShotSeversLimbs
                    ? $"One hit of {s.SeverMinCentiHp / 100f:0.#} HP or more takes an arm or a leg off, at most {s.MaxLimbsPerShot} per shot."
                    : "The health of each part decides when it comes off."), MessageType.None);
            foreach (var line in ShotTable(s, _weapons))
            {
                EditorGUILayout.LabelField(line, EditorStyles.miniLabel);
            }

            EditorGUILayout.HelpBox(
                $"A player with 100 HP survives {Mathf.Max(0, (10000 - 1) / Mathf.Max(1, s.StandingAttack.DamageCentiHp))} standing attacks.",
                MessageType.None);
            if (GUILayout.Button("Reset to defaults (keeps helmet, vest and the limb rule)"))
            {
                Undo.RecordObject(definition, "Reset zombie");
                definition.Settings = new ZombieSettings
                {
                    OneShotSeversLimbs = s.OneShotSeversLimbs, HelmetHits = s.HelmetHits, BodyArmorPermille = s.BodyArmorPermille,
                };
                EditorUtility.SetDirty(definition);
            }
        }

        /// <summary>Its share of the zombies in each zone, by the risk the map gives the zone.</summary>
        public static string WhereItAppears(ZombieDefinition definition, ZombieCatalog catalog)
        {
            if (catalog == null || System.Array.IndexOf(catalog.Definitions, definition) < 0)
            {
                return "Not in the zombie catalog: it never appears.";
            }

            var text = new StringBuilder("Share of the zombies by the risk of the zone (0 = outside of every zone):");
            for (var tier = 0; tier <= ZombieSpawnRules.MaxTier; tier++)
            {
                text.Append($"\n  risk {tier}: {ZombieSpawnRules.Share(catalog.Definitions, definition, tier) * 100f:0} %");
            }

            return text.ToString();
        }

        private static T Find<T>() where T : ScriptableObject
        {
            var guid = AssetDatabase.FindAssets("t:" + typeof(T).Name);
            return guid.Length > 0 ? AssetDatabase.LoadAssetAtPath<T>(AssetDatabase.GUIDToAssetPath(guid[0])) : null;
        }

        private static readonly int[] TableMetres = { 5, 15, 25, 40 };

        /// <summary>
        /// One line per weapon of the game: hits until a forearm, a thigh and the body are gone at each distance. A shotgun's
        /// numbers are pellets.
        /// </summary>
        public static string[] ShotTable(ZombieSettings zombie, WeaponCatalog catalog)
        {
            if (catalog == null)
            {
                return System.Array.Empty<string>();
            }

            var lines = new System.Collections.Generic.List<string>();
            lines.Add("hits for forearm / thigh / body at " + string.Join(", ", TableMetres) + " m");
            for (var w = 0; w < catalog.Weapons.Length; w++)
            {
                if (catalog.Weapons[w] == null)
                {
                    continue; // deleted, but its place in the catalog stays
                }

                var weapon = catalog.Bake(catalog.Weapons[w]);
                var line = new StringBuilder(catalog.Weapons[w].DisplayName).Append(weapon.ShotKind == ShotKind.Pellets ? " (pellets):" : ":");
                foreach (var metres in TableMetres)
                {
                    if (metres * 100 > weapon.MaxRangeCm)
                    {
                        line.Append("   -");
                        continue;
                    }

                    var limb = DamageModel.HitCentiHp(weapon, HitboxRegion.Torso, metres * 100);
                    var body = DamageModel.HitCentiHp(weapon, HitboxRegion.Torso, metres * 100, zombie.BodyArmorPermille);
                    line.Append("   ").Append(Count(zombie.HitsToSever(ZombiePart.ForearmL, limb, weapon.ShotKind)))
                        .Append(" / ").Append(Count(zombie.HitsToSever(ZombiePart.ThighL, limb, weapon.ShotKind)))
                        .Append(" / ").Append(Count(DamageModel.HitsToKill(zombie.BodyHealthCentiHp, body)));
                }

                lines.Add(line.ToString());
            }

            return lines.ToArray();

            string Count(int hits) => hits == int.MaxValue ? "-" : hits.ToString();
        }

        private void OnSceneGui(SceneView view)
        {
            var definition = target as ZombieDefinition;
            if (!_draw || definition == null)
            {
                return;
            }

            var origin = view.pivot;
            if (Physics.Raycast(origin + Vector3.up, Vector3.down, out var ground, 50f))
            {
                origin = ground.point;
            }

            foreach (var c in definition.Settings.Capsules(_stance))
            {
                Handles.color = ZombieHitShapes.Region(c.Part) switch
                {
                    HitboxRegion.Head => Color.red,
                    HitboxRegion.Torso => Color.yellow,
                    HitboxRegion.Arms => Color.cyan,
                    _ => Color.green,
                };
                Vector3 a = origin + (Vector3)c.A * 0.01f, b = origin + (Vector3)c.B * 0.01f;
                var radius = c.RadiusCm * 0.01f;
                var axis = (b - a).sqrMagnitude > 1e-6f ? (b - a).normalized : Vector3.up;
                var side = Vector3.Cross(axis, Mathf.Abs(axis.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
                var other = Vector3.Cross(axis, side);
                foreach (var end in new[] { a, b })
                {
                    Handles.DrawWireDisc(end, axis, radius);
                    Handles.DrawWireDisc(end, side, radius);
                    Handles.DrawWireDisc(end, other, radius);
                }

                foreach (var offset in new[] { side, -side, other, -other })
                {
                    Handles.DrawLine(a + offset * radius, b + offset * radius);
                }
            }

            Handles.color = Color.white;
            Handles.ArrowHandleCap(0, origin, Quaternion.identity, 0.8f, EventType.Repaint);
        }
    }
}
