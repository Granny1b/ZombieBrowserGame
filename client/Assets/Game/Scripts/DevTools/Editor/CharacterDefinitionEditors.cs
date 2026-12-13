using System.Collections.Generic;
using Game.Net;
using Game.Player;
using UnityEditor;
using UnityEngine;

namespace Game.DevTools.Editor
{
    /// <summary>
    /// Dev tool for <see cref="CharacterMovementDefinition"/> (definition of done, rule 5): the default inspector plus
    /// what the gait and stamina values mean in ticks and seconds, validation, the settings hash, reset, and Scene-view gizmos of the controller capsule per posture, the step
    /// offset and the soft-separation push radius, drawn at the Scene view's pivot (on the ground below it).
    /// </summary>
    [CustomEditor(typeof(CharacterMovementDefinition))]
    public sealed class CharacterMovementDefinitionEditor : UnityEditor.Editor
    {
        private void OnEnable() => SceneView.duringSceneGui += OnSceneGui;
        private void OnDisable() => SceneView.duringSceneGui -= OnSceneGui;

        public override void OnInspectorGUI()
        {
            var definition = (CharacterMovementDefinition)target;
            CharacterPreview.Header(
                "Shared by server and clients: a change needs new server and client builds (the [Defs] log lines show " +
                "the hash on both sides). Every player applies these values (motor and CharacterController) when it " +
                "spawns, so edits during play mode apply to the next spawn. The placeholder body mesh is sized when " +
                "the scene is generated: after a capsule change, run Tools > Setup > Create Grey-Box Scene.",
                $"Movement hash {StableHash.Format(definition.ComputeHash())}");

            EditorGUI.BeginChangeCheck();
            DrawDefaultInspector();
            if (EditorGUI.EndChangeCheck())
            {
                SceneView.RepaintAll();
            }

            EditorGUILayout.HelpBox(Derived(definition.Motor), MessageType.None);
            CharacterPreview.Problems(definition.Validate());
            CharacterPreview.Footer(definition, () =>
            {
                definition.Motor = PlayerMotorSettings.Default;
                definition.StandCapsule = CharacterMovementDefinition.DefaultStandCapsule;
                definition.CrouchCapsule = CharacterMovementDefinition.DefaultCrouchCapsule;
                definition.Controller = CharacterMovementDefinition.DefaultController;
            }, new Bounds(Vector3.up * 0.9f + Vector3.right * 0.6f, new Vector3(4f, 2.5f, 3f)));
        }

        /// <summary>What the gait and stamina values mean in ticks and seconds (exact for stamina, as simulated).</summary>
        private static string Derived(PlayerMotorSettings m)
        {
            const float tickRate = NetworkTimings.ServerTickRate;
            var t = PlayerMotorSimulation.Timings(m);
            string Ticks(int ticks) => $"{ticks} ticks ({ticks / tickRate:0.00} s)";
            string Ramp(float speed, float time) =>
                time > 0f && m.RunSpeed > 0f ? $"{speed / (m.RunSpeed / time):0.00} s" : "instant";
            var max = Mathf.Max(1, m.StaminaMax);
            return "Derived at " + tickRate + " ticks/s:\n" +
                   $"Speeds: walk {m.WalkSpeed:0.##}, run {m.RunSpeed:0.##}, sprint {m.SprintSpeed:0.##}, crouch {m.CrouchSpeed:0.##} m/s; " +
                   $"run backwards/sideways {m.RunSpeed * m.BackStrafeMultiplier:0.##}, run aiming {m.RunSpeed * m.AimSpeedMultiplier:0.##} m/s.\n" +
                   $"Acceleration: 0 -> run {Ramp(m.RunSpeed, m.AccelerationTime)}, 0 -> sprint {Ramp(m.SprintSpeed, m.AccelerationTime)}, " +
                   $"run -> 0 {Ramp(m.RunSpeed, m.DecelerationTime)}.\n" +
                   $"Sprint from full stamina: {Ticks(t.SprintTicksFromFull)} ({m.SprintDrainPerTick * tickRate / max * 100f:0.#}% per s).\n" +
                   $"Exhausted -> sprint again: {Ticks(t.ExhaustedToRestartTicks)} (regen delay {m.StaminaRegenDelayTicks} ticks, " +
                   $"restart at {100f * m.SprintRestartStamina / max:0.#}%).\n" +
                   $"Empty -> full: {Ticks(t.EmptyToFullTicks)}. A jump costs {100f * m.JumpStaminaCost / max:0.#}%.";
        }

        private void OnSceneGui(SceneView view)
        {
            var definition = target as CharacterMovementDefinition;
            if (definition == null || !CharacterPreview.Visible)
            {
                return;
            }

            var feet = CharacterPreview.Origin(view);
            var right = Vector3.right * CharacterPreview.PostureSpacing;
            var stand = definition.StandCapsule;
            var crouch = definition.CrouchCapsule;
            var motor = definition.Motor;

            Handles.color = new Color(0.3f, 0.9f, 0.4f);
            CharacterPreview.WireCapsule(feet, 0f, stand.Height, stand.Radius);
            Handles.Label(feet + Vector3.up * (stand.Height + 0.15f), $"stand {stand.Height:0.##} x r{stand.Radius:0.##}");

            Handles.color = new Color(0.95f, 0.8f, 0.2f);
            CharacterPreview.WireCapsule(feet + right, 0f, crouch.Height, crouch.Radius);
            Handles.Label(feet + right + Vector3.up * (crouch.Height + 0.15f),
                $"crouch {crouch.Height:0.##} x r{crouch.Radius:0.##}");

            // Step offset: the highest ledge the controller walks up.
            Handles.color = new Color(1f, 1f, 1f, 0.6f);
            Handles.DrawWireDisc(feet + Vector3.up * definition.Controller.StepOffset, Vector3.up, stand.Radius + 0.1f);
            Handles.Label(feet + Vector3.up * definition.Controller.StepOffset + Vector3.left * (stand.Radius + 0.15f),
                $"step {definition.Controller.StepOffset:0.##}");

            // Soft separation: players closer than this push each other apart (ADR 004).
            Handles.color = new Color(0.3f, 0.8f, 1f);
            Handles.DrawWireDisc(feet + Vector3.up * 0.02f, Vector3.up, motor.PushRadius);
            Handles.Label(feet + Vector3.back * motor.PushRadius,
                $"push radius {motor.PushRadius:0.##} m, max {motor.MaxPushSpeed:0.##} m/s");
        }
    }

    /// <summary>
    /// Dev tool for <see cref="HitboxLayoutDefinition"/>: the default inspector plus validation, the hash, reset, and
    /// Scene-view gizmos of the head / torso / legs capsules and the eye height per posture.
    /// </summary>
    [CustomEditor(typeof(HitboxLayoutDefinition))]
    public sealed class HitboxLayoutDefinitionEditor : UnityEditor.Editor
    {
        private static readonly Color HeadColor = new Color(1f, 0.3f, 0.3f);
        private static readonly Color TorsoColor = new Color(1f, 0.65f, 0.2f);
        private static readonly Color LegsColor = new Color(0.35f, 0.6f, 1f);
        private static readonly Color EyeColor = new Color(0.9f, 0.9f, 0.9f);

        private void OnEnable() => SceneView.duringSceneGui += OnSceneGui;
        private void OnDisable() => SceneView.duringSceneGui -= OnSceneGui;

        public override void OnInspectorGUI()
        {
            var definition = (HitboxLayoutDefinition)target;
            CharacterPreview.Header(
                "Shared by server and clients: the client claims hits against these capsules and the server rewinds " +
                "them, so a change needs new server and client builds. Installed as HitboxLayout.Active at start-up.",
                $"Hitbox hash {StableHash.Format(definition.Bake().ComputeHash())}");

            EditorGUI.BeginChangeCheck();
            DrawDefaultInspector();
            if (EditorGUI.EndChangeCheck())
            {
                SceneView.RepaintAll();
            }

            CharacterPreview.Problems(definition.Validate());
            CharacterPreview.Footer(definition, () =>
            {
                definition.Stand = HitboxLayoutSettings.DefaultStand;
                definition.Crouch = HitboxLayoutSettings.DefaultCrouch;
            }, new Bounds(Vector3.up * 0.9f + Vector3.right * 0.6f, new Vector3(4f, 2.5f, 3f)));
        }

        private void OnSceneGui(SceneView view)
        {
            var definition = target as HitboxLayoutDefinition;
            if (definition == null || !CharacterPreview.Visible)
            {
                return;
            }

            var feet = CharacterPreview.Origin(view);
            Draw(feet, definition.Stand, "stand");
            Draw(feet + Vector3.right * CharacterPreview.PostureSpacing, definition.Crouch, "crouch");
        }

        private static void Draw(Vector3 feet, in PostureHitboxes p, string label)
        {
            Handles.color = HeadColor;
            CharacterPreview.WireCapsule(feet, p.Head.Bottom, p.Head.Top, p.Head.Radius);
            Handles.color = TorsoColor;
            CharacterPreview.WireCapsule(feet, p.Torso.Bottom, p.Torso.Top, p.Torso.Radius);
            Handles.color = LegsColor;
            CharacterPreview.WireCapsule(feet, p.Legs.Bottom, p.Legs.Top, p.Legs.Radius);

            // Eye: where shots start (ADR 003, D5), with a short line along the facing (+Z).
            var eye = feet + Vector3.up * p.EyeHeight;
            Handles.color = EyeColor;
            Handles.DrawWireDisc(eye, Vector3.up, 0.05f);
            Handles.DrawLine(eye, eye + Vector3.forward * 0.6f);
            Handles.Label(eye + Vector3.forward * 0.65f, $"eye {p.EyeHeight:0.##}");
            Handles.Label(feet + Vector3.up * (p.Head.Top + 0.15f), label);
        }
    }

    /// <summary>
    /// Dev tool for <see cref="ThirdPersonCameraDefinition"/> (client-only): the default inspector plus validation,
    /// reset, and Scene-view gizmos at zero pitch and yaw (facing +Z), with the pivot at the default standing eye height:
    /// the pivot, both shoulders, the camera normal (right shoulder) and aiming, its collision sphere, the closest the
    /// camera comes to the shoulder, and the sphere inside which the local character is hidden. Edits apply in play mode
    /// at once (the rig reads the asset every frame). Live tuning arrives with the "Character Tuning" window.
    /// </summary>
    [CustomEditor(typeof(ThirdPersonCameraDefinition))]
    public sealed class ThirdPersonCameraDefinitionEditor : UnityEditor.Editor
    {
        private void OnEnable() => SceneView.duringSceneGui += OnSceneGui;
        private void OnDisable() => SceneView.duringSceneGui -= OnSceneGui;

        public override void OnInspectorGUI()
        {
            var definition = (ThirdPersonCameraDefinition)target;
            EditorGUILayout.HelpBox(
                "Client-only feel: not part of the character settings hash, the server never reads it. Read every " +
                "frame by ThirdPersonCameraRig, so edits during play mode apply at once. Q swaps the shoulder, right " +
                "mouse aims (camera only in this round).", MessageType.Info);
            EditorGUI.BeginChangeCheck();
            var visible = EditorGUILayout.Toggle("Show in Scene view", CharacterPreview.Visible);
            if (EditorGUI.EndChangeCheck())
            {
                CharacterPreview.Visible = visible;
                SceneView.RepaintAll();
            }

            EditorGUILayout.Space();
            EditorGUI.BeginChangeCheck();
            DrawDefaultInspector();
            if (EditorGUI.EndChangeCheck())
            {
                SceneView.RepaintAll();
            }

            var s = definition.Settings;
            EditorGUILayout.LabelField(
                $"Aim sensitivity x{CameraRigMath.SensitivityScale(s.AimFieldOfView, s.FieldOfView):0.###} " +
                $"({s.MouseDegreesPerPixel * CameraRigMath.SensitivityScale(s.AimFieldOfView, s.FieldOfView):0.####} deg/px)",
                EditorStyles.miniLabel);
            CharacterPreview.Problems(definition.Validate());
            CharacterPreview.Footer(definition, () => definition.Settings = ThirdPersonCameraSettings.Default,
                new Bounds(new Vector3(0f, 1.6f, -2f), new Vector3(3f, 3f, 6f)));
        }

        private void OnSceneGui(SceneView view)
        {
            var definition = target as ThirdPersonCameraDefinition;
            if (definition == null || !CharacterPreview.Visible)
            {
                return;
            }

            var s = definition.Settings;
            var feet = CharacterPreview.Origin(view);
            var pivot = feet + Vector3.up * HitboxLayoutSettings.DefaultStand.EyeHeight;
            var right = CameraRigMath.ShoulderPoint(pivot, 0f, CameraRigMath.ShoulderOffset(s, 1f, 0f));
            var left = CameraRigMath.ShoulderPoint(pivot, 0f, CameraRigMath.ShoulderOffset(s, -1f, 0f));
            var aimShoulder = CameraRigMath.ShoulderPoint(pivot, 0f, CameraRigMath.ShoulderOffset(s, 1f, 1f));
            var camera = right + Vector3.back * CameraRigMath.Distance(s, 0f);
            var aimCamera = aimShoulder + Vector3.back * CameraRigMath.Distance(s, 1f);

            // The standing capsule for scale.
            Handles.color = new Color(0.3f, 0.9f, 0.4f, 0.5f);
            var stand = CharacterMovementDefinition.DefaultStandCapsule;
            CharacterPreview.WireCapsule(feet, 0f, stand.Height, stand.Radius);

            Handles.color = new Color(1f, 0.85f, 0.3f);
            Handles.DrawWireDisc(pivot, Vector3.up, 0.08f);
            Handles.Label(pivot + Vector3.up * 0.12f + Vector3.left * 0.3f, "pivot (eye)");
            Handles.DrawLine(pivot, right);
            Handles.DrawDottedLine(pivot, left, 3f);
            Handles.DrawWireDisc(left, Vector3.up, 0.05f);
            Handles.Label(left + Vector3.up * 0.1f, "left shoulder (Q)");
            Handles.DrawDottedLine(right, camera, 4f);

            // Hidden-character sphere around the pivot.
            Handles.color = new Color(1f, 1f, 1f, 0.35f);
            Handles.DrawWireDisc(pivot, Vector3.right, s.HideCharacterDistance);
            Handles.DrawWireDisc(pivot, Vector3.up, s.HideCharacterDistance);

            Handles.color = new Color(0.4f, 0.8f, 1f);
            DrawCamera(camera, s.CollisionRadius, s.FieldOfView);
            Handles.Label(camera + Vector3.up * (s.CollisionRadius + 0.1f),
                $"camera {s.Distance:0.##} m, fov {s.FieldOfView:0}, collision r{s.CollisionRadius:0.##}");

            Handles.color = new Color(1f, 0.5f, 0.9f);
            Handles.DrawDottedLine(aimShoulder, aimCamera, 4f);
            DrawCamera(aimCamera, s.CollisionRadius, s.AimFieldOfView);
            Handles.Label(aimCamera + Vector3.down * (s.CollisionRadius + 0.1f),
                $"aim {s.AimDistance:0.##} m, fov {s.AimFieldOfView:0}");

            var closest = right + Vector3.back * s.MinDistance;
            Handles.color = new Color(1f, 0.4f, 0.4f);
            Handles.DrawWireDisc(closest, Vector3.forward, 0.06f);
            Handles.Label(closest + Vector3.down * 0.15f, $"min {s.MinDistance:0.##}");
        }

        private static void DrawCamera(Vector3 position, float radius, float fov)
        {
            Handles.DrawWireDisc(position, Vector3.up, radius);
            Handles.DrawWireDisc(position, Vector3.right, radius);
            // Vertical field of view as two lines 1 m long.
            var half = 0.5f * fov;
            Handles.DrawLine(position, position + Quaternion.Euler(-half, 0f, 0f) * Vector3.forward);
            Handles.DrawLine(position, position + Quaternion.Euler(half, 0f, 0f) * Vector3.forward);
        }
    }

    /// <summary>
    /// Dev tool for <see cref="CharacterAnimationDefinition"/> (client-only): the default inspector plus validation and
    /// reset. Edits apply in play mode at once (the driver reads the asset every frame). The remote airborne estimate's
    /// fixed limits (free-fall tolerance, take-off speed) are shown read-only: they follow from the pose quantization
    /// and the tick rate (<see cref="CharacterAnimationMath"/>).
    /// </summary>
    [CustomEditor(typeof(CharacterAnimationDefinition))]
    public sealed class CharacterAnimationDefinitionEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            var definition = (CharacterAnimationDefinition)target;
            EditorGUILayout.HelpBox(
                "Client-only feel: not part of the character settings hash, the server never reads it. Read every frame " +
                "by PlayerAnimationDriver, so edits during play mode apply at once. Remote players are animated from the " +
                "broadcast's flags (airborne, posture, aiming) and pitch. The generated NetPlayer prefab references this asset; regenerating the scene keeps " +
                "its values.", MessageType.Info);
            EditorGUILayout.Space();
            DrawDefaultInspector();
            CharacterPreview.Problems(definition.Validate());

            EditorGUILayout.Space();
            if (GUILayout.Button("Reset to defaults") &&
                EditorUtility.DisplayDialog("Reset to defaults", $"Reset {definition.name} to the code defaults?", "Reset", "Cancel"))
            {
                Undo.RecordObject(definition, "Reset to defaults");
                definition.Settings = CharacterAnimationSettings.Default;
                EditorUtility.SetDirty(definition);
            }
        }
    }

    /// <summary>Shared inspector parts and gizmo drawing of the character definition editors.</summary>
    internal static class CharacterPreview
    {
        public const float PostureSpacing = 1.2f;
        private const string VisiblePref = "Game.DevTools.CharacterPreview.Visible";

        public static bool Visible
        {
            get => EditorPrefs.GetBool(VisiblePref, true);
            set => EditorPrefs.SetBool(VisiblePref, value);
        }

        public static void Header(string note, string hash)
        {
            EditorGUILayout.HelpBox(note, MessageType.Info);
            EditorGUILayout.LabelField(hash, EditorStyles.boldLabel);
            EditorGUI.BeginChangeCheck();
            var visible = EditorGUILayout.Toggle("Show in Scene view", Visible);
            if (EditorGUI.EndChangeCheck())
            {
                Visible = visible;
                SceneView.RepaintAll();
            }

            EditorGUILayout.Space();
        }

        public static void Problems(List<string> problems)
        {
            foreach (var problem in problems)
            {
                EditorGUILayout.HelpBox(problem, MessageType.Warning);
            }
        }

        public static void Footer(Object target, System.Action resetToDefaults, Bounds localBounds)
        {
            EditorGUILayout.Space();
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Frame in Scene view") && SceneView.lastActiveSceneView != null)
                {
                    var view = SceneView.lastActiveSceneView;
                    view.Frame(new Bounds(Origin(view) + localBounds.center, localBounds.size), false);
                }

                if (GUILayout.Button("Reset to defaults") &&
                    EditorUtility.DisplayDialog("Reset to defaults", $"Reset {target.name} to the code defaults?", "Reset", "Cancel"))
                {
                    Undo.RecordObject(target, "Reset to defaults");
                    resetToDefaults();
                    EditorUtility.SetDirty(target);
                    SceneView.RepaintAll();
                }
            }
        }

        /// <summary>Feet position of the preview: on the level below the Scene view's pivot (y = 0 without a hit).</summary>
        public static Vector3 Origin(SceneView view)
        {
            var pivot = view != null ? view.pivot : Vector3.zero;
            if (Physics.Raycast(pivot + Vector3.up * 50f, Vector3.down, out var hit, 200f, GameLayers.LevelMask,
                    QueryTriggerInteraction.Ignore))
            {
                return hit.point;
            }

            return new Vector3(pivot.x, 0f, pivot.z);
        }

        /// <summary>A vertical capsule from <paramref name="bottom"/> to <paramref name="top"/> above the feet (total extent).</summary>
        public static void WireCapsule(Vector3 feet, float bottom, float top, float radius)
        {
            if (radius <= 0f)
            {
                return;
            }

            var a = feet + Vector3.up * (bottom + radius);
            var b = feet + Vector3.up * Mathf.Max(bottom + radius, top - radius);
            Handles.DrawWireDisc(a, Vector3.up, radius);
            Handles.DrawWireDisc(b, Vector3.up, radius);
            foreach (var side in new[] { Vector3.right, Vector3.forward, Vector3.left, Vector3.back })
            {
                Handles.DrawLine(a + side * radius, b + side * radius);
            }

            HalfCircle(b, Vector3.right, Vector3.up, radius);
            HalfCircle(b, Vector3.forward, Vector3.up, radius);
            HalfCircle(a, Vector3.right, Vector3.down, radius);
            HalfCircle(a, Vector3.forward, Vector3.down, radius);
        }

        private static readonly Vector3[] Arc = new Vector3[17];

        private static void HalfCircle(Vector3 centre, Vector3 across, Vector3 bulge, float radius)
        {
            for (var i = 0; i < Arc.Length; i++)
            {
                var angle = Mathf.PI * i / (Arc.Length - 1);
                Arc[i] = centre + (across * Mathf.Cos(angle) + bulge * Mathf.Sin(angle)) * radius;
            }

            Handles.DrawPolyLine(Arc);
        }
    }
}
