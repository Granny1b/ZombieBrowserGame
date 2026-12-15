using UnityEditor;
using UnityEngine;

namespace Game.Zombies.Editor
{
    [CustomEditor(typeof(ModularZombie))]
    public sealed class ModularZombieEditor : UnityEditor.Editor
    {
        private ZombiePart cut = ZombiePart.UpperArmR;
        private int seed = 41;
        private ZombieCombo combo = ZombieCombo.Clutch;

        public override void OnInspectorGUI()
        {
            var body = (ModularZombie)target;
            if (!body.Ready)
            {
                EditorGUILayout.HelpBox("Use a configured modular prefab. This object has no part library.", MessageType.Info);
                return;
            }

            if (Application.isPlaying && !Application.IsPlaying(body))
            {
                EditorGUILayout.HelpBox("Select a running scene instance to preview motion.", MessageType.Info);
                return;
            }
            if (DrawDefaultInspector())
            {
                Record(body);
                body.Refresh();
                Persist(body);
            }
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Outfit", EditorStyles.boldLabel);
            uint code = body.Appearance;
            using (new EditorGUILayout.HorizontalScope())
            {
                string text = EditorGUILayout.DelayedTextField("Outfit code", code.ToString("X7"));
                if (ZombieAnatomy.TryParseOutfit(text.Trim(), out uint parsed)) code = parsed;
                if (GUILayout.Button("Copy", GUILayout.Width(54))) EditorGUIUtility.systemCopyBuffer = code.ToString("X7");
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                for (int i = 0; i < ZombieAnatomy.Styles; i++)
                    if (GUILayout.Button(((ZombieStyle)i).ToString())) code = ZombieAnatomy.Preset((ZombieStyle)i);
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                seed = EditorGUILayout.IntField("Mix seed", seed);
                if (GUILayout.Button("Mix"))
                {
                    var random = new System.Random(seed);
                    for (int i = 0; i < ZombieAnatomy.Count; i++)
                        code = ZombieAnatomy.WithStyle(code, (ZombiePart)i, (ZombieStyle)random.Next(ZombieAnatomy.Styles));
                }
            }

            for (int i = 0; i < ZombieAnatomy.Count; i++)
            {
                var part = (ZombiePart)i;
                if (i >= 2 && (i - 2) % 3 == 0) EditorGUILayout.Space(4);
                string label = ObjectNames.NicifyVariableName(part.ToString());
                var style = (ZombieStyle)EditorGUILayout.EnumPopup(label, ZombieAnatomy.Style(code, part));
                code = ZombieAnatomy.WithStyle(code, part, style);
            }
            if (code != body.Appearance)
            {
                Record(body);
                body.SetAppearance(code);
                Persist(body);
            }
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Limb preview", EditorStyles.boldLabel);
            EditorGUILayout.LabelField("Missing", body.Loss.ToString(), EditorStyles.wordWrappedLabel);
            cut = (ZombiePart)EditorGUILayout.EnumPopup("Part", cut);
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(body.IsDead || cut == ZombiePart.Torso || ZombieAnatomy.Missing(body.Loss, cut)))
                    if (GUILayout.Button("Detach"))
                    {
                        Record(body);
                        body.Sever(cut);
                        Persist(body);
                    }
                if (GUILayout.Button("Restore body"))
                {
                    Record(body);
                    body.Restore(code, LimbLoss.None);
                    Persist(body);
                }
            }
            if (!Application.isPlaying)
            {
                EditorGUILayout.HelpBox("Edit mode previews parts. In Play mode, use a scene instance to preview motion and falling pieces.", MessageType.Info);
                return;
            }
            using (new EditorGUI.DisabledScope(body.IsDead))
            {
                bool alternate = EditorGUILayout.Toggle("Alternate performance", body.Alternate);
                if (alternate != body.Alternate) body.SetAlternate(alternate);
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("Idle")) body.SetMotion(false);
                    if (GUILayout.Button("Move")) body.SetMotion(true);
                    if (GUILayout.Button("Chase")) body.SetMotion(true, true);
                }
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("Attack left")) body.TryAttack(true);
                    if (GUILayout.Button("Attack right")) body.TryAttack(false);
                    if (GUILayout.Button("Die")) body.Die();
                }
                using (new EditorGUI.DisabledScope(body.IsBusy || !body.CanTravel))
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        combo = (ZombieCombo)EditorGUILayout.EnumPopup(combo);
                        using (new EditorGUI.DisabledScope(ZombiePerformance.Combo(body.Loss, combo, body.Alternate) == null))
                            if (GUILayout.Button("Two-arm attack")) body.TryCombo(combo);
                    }
                    EditorGUILayout.LabelField("Pivot visual in place", EditorStyles.boldLabel);
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        foreach (int turn in new[] { -180, -90, -45, 45, 90, 180 })
                        {
                            int degrees = Mathf.Abs(turn);
                            using (new EditorGUI.DisabledScope(body.NeedsCrawl && degrees != 45))
                                if (GUILayout.Button((turn < 0 ? "L " : "R ") + degrees))
                                    body.TryPivot(turn < 0, degrees, true);
                        }
                    }
                }
            }
            if (body.TryGetComponent<ZombieAudio>(out var audio) && audio.bank)
            {
                EditorGUILayout.LabelField("Sound preview", EditorStyles.boldLabel);
                using (new EditorGUILayout.HorizontalScope())
                {
                    using (new EditorGUI.DisabledScope(body.IsDead))
                    {
                        if (GUILayout.Button("Alert")) audio.PlayAlert();
                        if (GUILayout.Button("Scream")) audio.PlayAlert(true);
                        if (GUILayout.Button("Pain")) audio.PlayPain();
                    }
                    if (GUILayout.Button("Impact")) audio.PlayImpact();
                }
            }
            EditorGUILayout.LabelField(body.CurrentClip ?? "Waiting for Animator");
        }

        private static void Record(ModularZombie body)
        {
            if (!Application.isPlaying)
                Undo.RegisterFullObjectHierarchyUndo(body.gameObject, "Change zombie body");
        }

        private static void Persist(ModularZombie body)
        {
            if (Application.isPlaying) return;
            EditorUtility.SetDirty(body);
            foreach (var component in body.GetComponentsInChildren<Component>(true))
                if (component && PrefabUtility.IsPartOfPrefabInstance(component))
                    PrefabUtility.RecordPrefabInstancePropertyModifications(component);
            SceneView.RepaintAll();
        }
    }
}
