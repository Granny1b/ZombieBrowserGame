using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.DevTools.Editor;
using Game.Player;
using Game.Weapons;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.DevTools.WeaponCreator
{
    /// <summary>What the weapon sounds like: the sounds of another weapon, and the owner's own files for single events.</summary>
    internal sealed class SoundsTab : WeaponTab
    {
        private const string Dialog = "Weapon sounds";

        public SoundsTab(WeaponCreatorWindow window)
            : base(window)
        {
        }

        public override void Leave() => SoundPreview.Stop();

        protected override void Build()
        {
            var page = Scroll();
            page.Add(Borrowed());
            if (!WeaponSounds.Ready)
            {
                page.Add(ToolUi.Note(WeaponSounds.NotReady));
                return;
            }

            foreach (var sound in WeaponSounds.Events(Weapon))
            {
                page.Add(Event(sound));
            }
        }

        private VisualElement Borrowed()
        {
            var box = ToolUi.Section("Sounds like", "The weapon uses all sounds of another weapon. Below you can give it its own sound for one thing at a time.");
            if (WeaponVisualsGenerator.IsStarter(Weapon.Id))
            {
                box.Add(new Label("This weapon has its own sounds. Other weapons can use them."));
                return box;
            }

            var donors = Window.Weapons.Where(w => WeaponSounds.CanBorrow(Weapon, w)).ToList();
            box.Add(ToolUi.Field("Sounds like", ChoiceField(donors, WeaponWords.Name,
                () => donors.Find(w => PlayerAudio.OwnSoundId(w, "fire") == Weapon.FireSoundId),
                donor =>
                {
                    WeaponCreatorWindow.Try(() => Window.Change("Change Sounds", () => WeaponSounds.BorrowFrom(Weapon, donor)));
                    Window.Reload();
                })));
            return box;
        }

        private VisualElement Event(WeaponSounds.SoundEvent sound)
        {
            var use = WeaponSounds.Current(Weapon, sound.Suffix);
            var box = ToolUi.Section(sound.Name, sound.Help);
            var from = new Label(use.Sound == null ? sound.Optional ? "No sound. That is fine for this one." : "No sound yet."
                : use.OwnFiles ? "Your own sound" + Files(use)
                : use.BorrowedFrom != null ? $"From {use.BorrowedFrom}" + Files(use)
                : "The game's sound" + Files(use));
            from.style.width = 250;
            if (use.Sound == null && !sound.Optional)
            {
                from.style.color = ToolUi.Bad;
            }

            var play = ToolUi.Button("Play", () =>
            {
                var clips = use.Sound.Clips.Where(c => c != null).ToList();
                SoundPreview.Play(clips[Random.Range(0, clips.Count)], WeaponSounds.GetVolume(use.Id));
            }, "With more than one file, another one can come each time.");
            play.SetEnabled(use.Sound != null);
            var top = ToolUi.Row(play, from);
            if (use.Sound != null)
            {
                var volume = SlideField(0f, 100f, () => Mathf.Round(WeaponSounds.GetVolume(use.Id) * 100f), v =>
                {
                    WeaponSounds.SetVolume(use.Id, v / 100f);
                    Window.Refresh();
                });
                volume.style.maxWidth = 260;
                top.Add(new Label("Volume  "));
                top.Add(volume);
                top.Add(Unit("%"));
                if (use.BorrowedFrom != null)
                {
                    top.Add(Unit($"(changes {use.BorrowedFrom} too)"));
                }
            }

            box.Add(top);
            var bottom = ToolUi.Row(DropZone(sound), ToolUi.Button("Use own sound...", () => AskForFiles(sound)));
            bottom.style.marginTop = 4;
            if (use.OwnFiles)
            {
                bottom.Add(ToolUi.Button(WeaponVisualsGenerator.IsStarter(Weapon.Id) ? "Back to the game's sound" : "Back to the borrowed sound", () => RemoveOwn(sound)));
            }

            box.Add(bottom);
            return box;
        }

        private static string Files(in WeaponSounds.InUse use)
        {
            var count = use.Sound.Clips.Count(c => c != null);
            return count > 1 ? $" ({count} files)" : string.Empty;
        }

        private VisualElement DropZone(WeaponSounds.SoundEvent sound)
        {
            var zone = new Label("Drop sound files here, from the Project window or from a folder");
            zone.style.height = 30;
            zone.style.flexGrow = 1;
            zone.style.marginRight = 6;
            zone.style.unityTextAlign = TextAnchor.MiddleCenter;
            zone.style.color = ToolUi.Muted;
            ToolUi.Round(zone, 4);
            ToolUi.Border(zone, ToolUi.Line);
            zone.RegisterCallback<DragUpdatedEvent>(_ =>
            {
                var fits = Dragged().Count > 0;
                DragAndDrop.visualMode = fits ? DragAndDropVisualMode.Copy : DragAndDropVisualMode.Rejected;
                ToolUi.Border(zone, fits ? ToolUi.Accent : ToolUi.Line);
            });
            zone.RegisterCallback<DragLeaveEvent>(_ => ToolUi.Border(zone, ToolUi.Line));
            zone.RegisterCallback<DragPerformEvent>(_ =>
            {
                var files = Dragged();
                DragAndDrop.AcceptDrag();
                ToolUi.Border(zone, ToolUi.Line);
                if (files.Count > 0)
                {
                    zone.schedule.Execute(() => SetOwn(sound, files)); // a question inside a drag would block it
                }
            });
            return zone;
        }

        private static List<string> Dragged() => DragAndDrop.paths.Where(LocalSoundSetup.IsSoundFile).ToList();

        /// <summary>The file panel gives one file at a time, so it asks for the next one.</summary>
        private void AskForFiles(WeaponSounds.SoundEvent sound)
        {
            var files = new List<string>();
            var folder = string.Empty;
            do
            {
                var file = EditorUtility.OpenFilePanelWithFilters($"{sound.Name}: choose a sound", folder, new[] { "Sounds", "wav,ogg,mp3,aif,aiff" });
                if (string.IsNullOrEmpty(file))
                {
                    break;
                }

                files.Add(file);
                folder = Path.GetDirectoryName(file);
            }
            while (EditorUtility.DisplayDialog(Dialog, "Do you want to add another file? The game then picks one of them at random each time.",
                "Choose another one", "That is all"));

            if (files.Count > 0)
            {
                SetOwn(sound, files);
            }
        }

        private void SetOwn(WeaponSounds.SoundEvent sound, List<string> files)
        {
            var old = WeaponSounds.OwnFiles(Weapon, sound.Suffix);
            if (old.Count > 0)
            {
                var answer = EditorUtility.DisplayDialogComplex(Dialog,
                    $"{WeaponWords.Name(Weapon)} already has its own sound for \"{sound.Name}\". Replace it, or add the new files to it?\n\n" +
                    "Replaced files go to the recycle bin. Your originals stay where they are.", "Replace", "Cancel", "Add");
                if (answer == 1)
                {
                    return;
                }

                if (answer == 2)
                {
                    files = old.Concat(files).ToList();
                }
            }

            WeaponCreatorWindow.Try(() => WeaponSounds.SetOwn(Weapon, sound.Suffix, files));
            Window.Reload();
        }

        private void RemoveOwn(WeaponSounds.SoundEvent sound)
        {
            if (EditorUtility.DisplayDialog(Dialog, $"Take your own sound for \"{sound.Name}\" away? The copies go to the recycle bin. Your originals stay where they are.",
                    "Take it away", "Cancel"))
            {
                WeaponCreatorWindow.Try(() => WeaponSounds.RemoveOwn(Weapon, sound.Suffix));
                Window.Reload();
            }
        }
    }
}
