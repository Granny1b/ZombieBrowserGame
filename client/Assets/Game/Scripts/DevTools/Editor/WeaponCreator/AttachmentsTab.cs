using System;
using System.Collections.Generic;
using System.Linq;
using Game.Core;
using Game.DevTools.AnimationReview;
using Game.DevTools.Editor;
using Game.Net.Combat;
using Game.Weapons;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.DevTools.WeaponCreator
{
    /// <summary>Which places for parts the weapon has, and where they are on its model, with a live picture (ADR 040).</summary>
    internal sealed class AttachmentsTab : WeaponTab
    {
        private const string Nothing = "nothing";

        private readonly WeaponPicture _view;

        /// <summary>The part the owner looks at in each place.</summary>
        private readonly Dictionary<AttachmentSlotFlags, AttachmentDefinition> _shown = new Dictionary<AttachmentSlotFlags, AttachmentDefinition>();

        private string _weaponId;

        public AttachmentsTab(WeaponCreatorWindow window)
            : base(window) => _view = new WeaponPicture(() => Weapon, WeaponHoldPreview.Pose.ModelOnly) { ShowMarks = false };

        public override void Leave() => _view.Dispose();

        protected override void Build()
        {
            var page = Scroll();
            if (Weapon.IsMelee)
            {
                page.Add(ToolUi.Note("A melee weapon takes no parts."));
                return;
            }

            var catalog = AttachmentCatalog.Load();
            if (catalog == null || catalog.Visuals == null)
            {
                page.Add(ToolUi.Note("There are no parts yet. Use the menu Tools > Setup > Create Starter Attachments."));
                return;
            }

            if (_weaponId != Weapon.Id)
            {
                _weaponId = Weapon.Id;
                _shown.Clear();
                foreach (var part in catalog.StandardsOf(Weapon))
                {
                    _shown[part.Slot] = part;
                }
            }

            Root.style.flexDirection = FlexDirection.Row;
            page.style.flexBasis = 0;
            page.Add(ToolUi.Note("Players find parts and put them on a weapon that has a place for them. A change here needs a new build of the server and the game; publishing sends only numbers."));
            var alike = Window.Weapons.Where(w => w != Weapon && w.ModelId == Weapon.ModelId).Select(WeaponWords.Name).ToList();
            if (alike.Count > 0)
            {
                page.Add(ToolUi.Note($"This model is shared with {string.Join(", ", alike)}: a spot that you move here moves there too."));
            }

            foreach (var place in WeaponPlaces.All)
            {
                page.Add(Place(catalog, place));
            }

            var hidden = WeaponPlaces.All.Where(p => WeaponPlaces.Has(Weapon, p)).SelectMany(p => WeaponPlaces.Fitting(catalog, Weapon, p))
                .Where(p => AssetRegistry.Resolve(p.ModelId, null)?.Prefab == null).ToList();
            if (hidden.Count > 0)
            {
                page.Insert(0, Hidden(hidden));
            }

            Root.Add(_view.Build());
            OnShow(() =>
            {
                _view.Parts = WeaponPlaces.All.Where(p => WeaponPlaces.Has(Weapon, p) && _shown.TryGetValue(p, out var part) && part != null).Select(p => _shown[p]).ToList();
                _view.Draw();
            });
        }

        /// <summary>Their models are not among those the next build takes from this PC.</summary>
        private VisualElement Hidden(List<AttachmentDefinition> parts)
        {
            var box = ToolUi.Section("Models that are missing", $"The next build would not show these parts: {string.Join(", ", parts.Select(p => p.DisplayName))}. They work, but nobody sees them.");
            box.Add(ToolUi.Row(ToolUi.Button("Put their models into the game", () =>
                {
                    WeaponCreatorWindow.Busy("The models of the parts are being made ready...", AttachmentLocalLook.Create);
                    Window.Reload();
                }, "Needs the packs on this computer.")));
            return box;
        }

        private VisualElement Place(AttachmentCatalog catalog, AttachmentSlotFlags place)
        {
            var box = ToolUi.Section(WeaponPlaces.Name(place));
            var parts = WeaponPlaces.Fitting(catalog, Weapon, place);
            var has = new Toggle { text = "Parts can go here", value = WeaponPlaces.Has(Weapon, place) };
            has.RegisterValueChangedCallback(e =>
            {
                Window.Change("Change Places", () => WeaponPlaces.Set(Weapon, place, e.newValue));
                if (e.newValue)
                {
                    AddSpot(catalog.Visuals, place);
                    _shown[place] = parts.FirstOrDefault();
                }

                Window.Reload();
            });
            box.Add(has);
            if (!has.value)
            {
                return box;
            }

            if (parts.Count == 0)
            {
                box.Add(ToolUi.Note("No part is made for this kind of weapon yet, so nothing can go here."));
                return box;
            }

            var options = new List<AttachmentDefinition> { null };
            options.AddRange(parts);
            box.Add(Explained("Show on the picture", ChoiceField(options, p => p != null ? p.DisplayName : Nothing,
                () => _shown.TryGetValue(place, out var part) ? part : null, p =>
                {
                    _shown[place] = p;
                    Show();
                }), "To look at it here; it changes nothing."));
            if (WeaponPlaces.IndexOf(catalog.Visuals, Weapon.ModelId, place) < 0)
            {
                box.Add(ToolUi.Note("The model has no spot for it yet: a part works, but nobody sees it."));
                box.Add(ToolUi.Row(ToolUi.Button("Make a spot", () =>
                {
                    AddSpot(catalog.Visuals, place);
                    Window.Reload();
                })));
                return box;
            }

            var axes = new[] { "Left / right", "Down / up", "Back / forward" };
            for (var i = 0; i < 3; i++)
            {
                var axis = i;
                box.Add(ToolUi.Field(axes[i], ToolUi.Row(SlideField(-100f, 150f, () => Spot(catalog.Visuals, place).Position[axis] * 100f,
                    v => Move(catalog.Visuals, place, (ref AttachmentVisualDefinition.Mount m) => m.Position[axis] = v / 100f)), Unit("cm"))));
            }

            box.Add(Explained("Size", ToolUi.Row(SlideField(30f, 200f, () => Spot(catalog.Visuals, place).Scale is var s && s > 0f ? s * 100f : 100f,
                v => Move(catalog.Visuals, place, (ref AttachmentVisualDefinition.Mount m) => m.Scale = Mathf.Approximately(v, 100f) ? 0f : v / 100f)), Unit("%")),
                "Of every part in this place."));
            return box;
        }

        private delegate void MountEdit(ref AttachmentVisualDefinition.Mount mount);

        /// <summary>Empty after an Undo took the spot away; the page is built anew then.</summary>
        private AttachmentVisualDefinition.Mount Spot(AttachmentVisualDefinition visuals, AttachmentSlotFlags place)
        {
            var index = WeaponPlaces.IndexOf(visuals, Weapon.ModelId, place);
            return index >= 0 ? visuals.Mounts[index] : default;
        }

        private void Move(AttachmentVisualDefinition visuals, AttachmentSlotFlags place, MountEdit edit)
        {
            var index = WeaponPlaces.IndexOf(visuals, Weapon.ModelId, place);
            if (index < 0)
            {
                return;
            }

            Undo.RecordObject(visuals, "Move Part");
            edit(ref visuals.Mounts[index]);
            EditorUtility.SetDirty(visuals);
            Window.Refresh();
        }

        private void AddSpot(AttachmentVisualDefinition visuals, AttachmentSlotFlags place)
        {
            var looks = WeaponVisualsGenerator.Ensure().Entries.Where(e => e.ModelId == Weapon.ModelId).ToArray();
            var look = looks.FirstOrDefault(e => !string.IsNullOrEmpty(e.PrefabName));
            Undo.RecordObject(visuals, "Make Spot");
            if (WeaponPlaces.AddSpot(visuals, Weapon.ModelId, place, look.ModelId != null ? look : looks.FirstOrDefault()))
            {
                EditorUtility.SetDirty(visuals);
            }
        }
    }
}
