using Game.Net;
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

        private void OnEnable() => SceneView.duringSceneGui += OnSceneGui;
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

            var s = definition.Settings;
            EditorGUILayout.HelpBox(
                $"Hits of 19 damage (carbine): body {Hits(s.BodyHealthCentiHp)}, head {Hits(s.HeadHealthCentiHp, 2)}, upper arm " +
                $"{Hits(s.UpperArmHealthCentiHp)}, forearm {Hits(s.ForearmHealthCentiHp)}, hand {Hits(s.HandHealthCentiHp)}, thigh " +
                $"{Hits(s.ThighHealthCentiHp)}, shin {Hits(s.ShinHealthCentiHp)}, foot {Hits(s.FootHealthCentiHp)}.\n" +
                $"A player with 100 HP survives {Mathf.Max(0, (10000 - 1) / Mathf.Max(1, s.StandingAttack.DamageCentiHp))} standing attacks.",
                MessageType.None);
            if (GUILayout.Button("Reset to defaults"))
            {
                Undo.RecordObject(definition, "Reset zombie");
                definition.Settings = new ZombieSettings();
                EditorUtility.SetDirty(definition);
            }
        }

        private static int Hits(int health, int multiplier = 1) => Mathf.CeilToInt(health / (1900f * multiplier));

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
