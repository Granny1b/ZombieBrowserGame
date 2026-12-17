using System;
using System.Collections.Generic;
using System.Linq;
using Game.DevTools.Editor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Game.Inventory.Editor
{
    /// <summary>The loot spots in the Scene view while the Loot Editor is open: draws them, selects them and places new ones.</summary>
    internal sealed class LootSceneOverlay
    {
        private const float LabelMetres = 60f;

        /// <summary>What the game draws (<c>GroundViews</c>).</summary>
        private static readonly Vector3 CrateSize = new Vector3(1f, 0.6f, 0.6f);

        private static readonly int PickHint = "LootSpotPick".GetHashCode();
        private static readonly int PlaceHint = "LootSpotPlace".GetHashCode();

        private readonly Func<IReadOnlyList<LootSpot>> _spots;
        private readonly Action<LootSpot, bool> _pick;
        private readonly Action<Vector3> _place;
        private readonly Action _stop;
        private GUIStyle _label, _selectedLabel;

        /// <param name="pick">A spot was clicked; true = add it to the selection, or take it out.</param>
        /// <param name="place">The ground was clicked while placing.</param>
        /// <param name="stop">Escape was pressed while placing.</param>
        public LootSceneOverlay(Func<IReadOnlyList<LootSpot>> spots, Action<LootSpot, bool> pick, Action<Vector3> place, Action stop)
        {
            _spots = spots;
            _pick = pick;
            _place = place;
            _stop = stop;
        }

        /// <summary>The settings of new spots while placing, else null.</summary>
        public LootLayout.Spot Placing { get; set; }

        public void OnSceneGui(SceneView view)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || PrefabStageUtility.GetCurrentPrefabStage() != null)
            {
                return;
            }

            _label ??= new GUIStyle(EditorStyles.whiteBoldLabel) { alignment = TextAnchor.UpperCenter };
            _selectedLabel ??= new GUIStyle(_label) { fontSize = 15 };
            var e = Event.current;
            var camera = view.camera.transform;
            var selected = new HashSet<GameObject>(Selection.gameObjects);
            foreach (var spot in _spots().Where(s => s != null && s.gameObject.activeInHierarchy))
            {
                var at = spot.transform.position;
                var isSelected = selected.Contains(spot.gameObject);
                if (Placing == null)
                {
                    // Where one spot is selected, its dot is left to Unity's move arrows (Ctrl + Shift there drags it along the ground).
                    Pick(e, spot, Vector3.Dot(camera.forward, at - camera.position) > 0f &&
                                  (!isSelected || selected.Count > 1 || e.shift != e.control));
                }

                if (e.type == EventType.Repaint)
                {
                    Draw(at, spot.TableId, spot.CrateSlots > 0, spot.SpreadM, isSelected);
                    if (isSelected || (at - camera.position).sqrMagnitude < LabelMetres * LabelMetres)
                    {
                        Handles.Label(at + Vector3.up * (spot.CrateSlots > 0 ? 0.9f : 0.4f), $"{spot.name}\n{LootWords.Table(spot.TableId)}",
                            isSelected ? _selectedLabel : _label);
                    }
                }
            }

            if (Placing != null)
            {
                Place(view, e);
            }
        }

        /// <summary>Only the dot in the middle can be clicked, so the things around it and Unity's own tools still work.</summary>
        private void Pick(Event e, LootSpot spot, bool canClick)
        {
            var id = GUIUtility.GetControlID(PickHint, FocusType.Passive);
            if (e.type == EventType.Layout && canClick)
            {
                HandleUtility.AddControl(id, HandleUtility.DistanceToCircle(spot.transform.position, DotSize(spot.transform.position)));
            }
            else if (e.type == EventType.MouseDown && e.button == 0 && !e.alt && !Tools.viewToolActive && canClick &&
                     (HandleUtility.nearestControl == id || IsUnderShiftHandle(e, spot)))
            {
                _pick(spot, e.shift || e.control);
                e.Use();
            }
        }

        /// <summary>With Shift held Unity puts a handle of its own over the dot of the selected spot, and that one would win.</summary>
        private static bool IsUnderShiftHandle(Event e, LootSpot spot) => e.shift && Selection.activeGameObject == spot.gameObject &&
            HandleUtility.DistanceToCircle(spot.transform.position, DotSize(spot.transform.position)) <= 0f;

        private void Place(SceneView view, Event e)
        {
            var id = GUIUtility.GetControlID(PlaceHint, FocusType.Passive);
            switch (e.type)
            {
                case EventType.Layout:
                    HandleUtility.AddDefaultControl(id); // or Unity would select what is under the mouse
                    break;

                case EventType.KeyDown when e.keyCode == KeyCode.Escape:
                    e.Use();
                    _stop();
                    break;

                case EventType.MouseMove:
                    view.Repaint();
                    break;

                case EventType.Repaint:
                    if (LootSpotCheck.PlaceUnder(HandleUtility.GUIPointToWorldRay(e.mousePosition), out var preview))
                    {
                        Draw(preview, Placing.TableId, Placing.CrateSlots > 0, Placing.SpreadM, true);
                    }

                    break;

                case EventType.MouseDown when e.button == 0 && !e.alt && !Tools.viewToolActive && HandleUtility.nearestControl == id:
                    if (LootSpotCheck.PlaceUnder(HandleUtility.GUIPointToWorldRay(e.mousePosition), out var place))
                    {
                        _place(place);
                    }

                    e.Use();
                    break;
            }
        }

        private static void Draw(Vector3 at, string tableId, bool crate, float spread, bool strong)
        {
            var colour = LootWords.Colour(tableId);
            Handles.color = colour;
            if (crate)
            {
                Handles.DrawWireCube(at + Vector3.up * (CrateSize.y / 2f), CrateSize);
                if (strong)
                {
                    Handles.DrawWireCube(at + Vector3.up * (CrateSize.y / 2f), CrateSize * 1.06f);
                }
            }
            else
            {
                var disc = at + Vector3.up * 0.05f;
                Handles.DrawWireDisc(disc, Vector3.up, spread, strong ? 4f : 1.5f);
                Handles.color = new Color(colour.r, colour.g, colour.b, strong ? 0.35f : 0.15f);
                Handles.DrawSolidDisc(disc, Vector3.up, spread);
            }

            Handles.color = strong ? Color.white : colour;
            Handles.DotHandleCap(0, at, Quaternion.identity, DotSize(at) * (strong ? 1.4f : 1f), EventType.Repaint);
        }

        private static float DotSize(Vector3 at) => HandleUtility.GetHandleSize(at) * 0.05f;
    }
}
