using Game.DevTools.Editor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace Game.Inventory.Editor
{
    /// <summary>
    /// The Loot Editor (ADR 012): where loot lies on the map (<see cref="LootSpotsTab"/>) and what drops
    /// (<see cref="LootTablesTab"/>). The window holds what both share and tells them when something changed.
    /// </summary>
    public sealed class LootEditorWindow : EditorWindow
    {
        [SerializeField] private bool _showSpots;
        [SerializeField] private string _tableId = "loot.house";
        [SerializeField] private int _level = 1;

        private LootSpotsTab _spots;
        private LootTablesTab _tables;
        private Button _spotsButton, _tablesButton;
        private VisualElement _body;
        private Label _playing;

        /// <summary>The table that is open in "What drops".</summary>
        internal string TableId
        {
            get => _tableId;
            set => _tableId = value;
        }

        /// <summary>The level that is open in "What drops", 1 to 4.</summary>
        internal int Level
        {
            get => _level;
            set => _level = Mathf.Clamp(value, 1, LootWords.Levels.Length);
        }

        internal LootSpotsTab Spots => _spots;

        [MenuItem("Tools/Loot Editor", priority = 0)]
        private static void OpenFromMenu() => Open();

        /// <summary>Opens the window on a table ("What drops") or on the spots of the map. Without arguments: where it was.</summary>
        public static void Open(string tableId = null, bool spots = false)
        {
            var window = GetWindow<LootEditorWindow>("Loot Editor");
            if (tableId != null)
            {
                window.ShowTable(tableId);
            }
            else if (spots)
            {
                window.ShowTab(true);
            }
        }

        /// <summary>True = "Spots on the map", false = "What drops".</summary>
        public void ShowTab(bool spots)
        {
            _showSpots = spots;
            if (_body != null)
            {
                RefreshTabs();
            }
        }

        /// <param name="level">1 to 4, 0 = the one that was open.</param>
        public void ShowTable(string tableId, int level = 0)
        {
            _tableId = tableId;
            if (level > 0)
            {
                Level = level;
            }

            ShowTab(false);
        }

        private void OnEnable()
        {
            minSize = new Vector2(980f, 600f);
            SceneView.duringSceneGui += OnSceneGui;
            Undo.undoRedoPerformed += OnUndo;
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
            EditorSceneManager.activeSceneChangedInEditMode += OnSceneChanged;
            LootSpot.HideGizmos = true;
        }

        private void OnDisable()
        {
            SceneView.duringSceneGui -= OnSceneGui;
            Undo.undoRedoPerformed -= OnUndo;
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            EditorSceneManager.activeSceneChangedInEditMode -= OnSceneChanged;
            LootSpot.HideGizmos = false;
            _spots?.StopPlacing();
            SceneView.RepaintAll();
        }

        private void CreateGUI()
        {
            var root = rootVisualElement;
            root.Clear();
            root.style.paddingLeft = root.style.paddingRight = root.style.paddingTop = 8;

            _spotsButton = ToolUi.Button("Spots on the map", () => ShowTab(true));
            _tablesButton = ToolUi.Button("What drops", () => ShowTab(false));
            foreach (var button in new[] { _spotsButton, _tablesButton })
            {
                button.style.height = 28;
                button.style.fontSize = 13;
            }

            var tabs = ToolUi.Row(_spotsButton, _tablesButton);
            tabs.style.marginBottom = 8;
            tabs.style.flexShrink = 0;
            root.Add(tabs);

            _playing = new Label("The game is running. Stop it to change loot.");
            _playing.style.color = ToolUi.Bad;
            _playing.style.marginBottom = 8;
            root.Add(_playing);

            _body = new VisualElement();
            _body.style.flexGrow = 1;
            _body.style.flexShrink = 1;
            _body.style.minHeight = 0;
            _spots = new LootSpotsTab(this);
            _tables = new LootTablesTab(this);
            _body.Add(_spots.Root);
            _body.Add(_tables.Root);
            root.Add(_body);

            var footer = ToolUi.Note("Players get changes after a new server build.");
            footer.style.flexShrink = 0;
            footer.style.marginTop = 6;
            root.Add(footer);

            RefreshTabs();
        }

        private void RefreshTabs()
        {
            var playing = EditorApplication.isPlayingOrWillChangePlaymode;
            _playing.style.display = playing ? DisplayStyle.Flex : DisplayStyle.None;
            _body.SetEnabled(!playing);
            LootSpot.HideGizmos = !playing;
            if (playing || !_showSpots)
            {
                _spots.StopPlacing();
            }

            Mark(_spotsButton, _showSpots);
            Mark(_tablesButton, !_showSpots);
            _spots.Root.style.display = _showSpots ? DisplayStyle.Flex : DisplayStyle.None;
            _tables.Root.style.display = _showSpots ? DisplayStyle.None : DisplayStyle.Flex;

            // The Scene view shows the spots whatever tab is open.
            _spots.Refresh();
            if (!_showSpots)
            {
                _tables.Refresh();
            }

            SceneView.RepaintAll();
        }

        private static void Mark(Button tab, bool open)
        {
            tab.style.unityFontStyleAndWeight = open ? FontStyle.Bold : FontStyle.Normal;
            tab.style.color = open ? ToolUi.Accent : ToolUi.Muted;
            tab.style.borderBottomWidth = open ? 2 : 0;
            tab.style.borderBottomColor = ToolUi.Accent;
        }

        // ------------------------------------------------------------------ something changed

        private void OnUndo()
        {
            if (_body == null)
            {
                return;
            }

            // A change is saved at once, so taking it back is too.
            foreach (var table in ItemContentGenerator.FindTables())
            {
                AssetDatabase.SaveAssetIfDirty(table);
            }

            RefreshTabs();
        }

        /// <summary>The Inspector or another tool may have changed something. Only then, or a click would lose what it points at.</summary>
        private void OnFocus()
        {
            if (_body == null)
            {
                return;
            }

            if (_spots.IsOutOfDate() || !_showSpots && _tables.IsOutOfDate())
            {
                RefreshTabs();
            }
        }

        private void OnHierarchyChange()
        {
            if (_body != null && _spots.IsOutOfDate())
            {
                _spots.Refresh();
            }
        }

        private void OnSelectionChange()
        {
            if (_body != null)
            {
                _spots.ShowSelection();
            }
        }

        private void OnPlayModeChanged(PlayModeStateChange change)
        {
            if (_body != null)
            {
                RefreshTabs();
            }
        }

        private void OnSceneChanged(Scene before, Scene after)
        {
            if (_body != null)
            {
                _spots.StopPlacing();
                rootVisualElement.schedule.Execute(RefreshTabs); // when the new scene is complete
            }
        }

        private void OnSceneGui(SceneView view) => _spots?.OnSceneGui(view);
    }
}
