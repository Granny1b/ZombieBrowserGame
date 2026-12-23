using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Game.Contracts.Content;
using Game.DevTools.Editor;
using Game.Inventory.Editor;
using Game.Weapons;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using When = Game.DevTools.WeaponCreator.ContentDifference.When;

namespace Game.DevTools.WeaponCreator
{
    /// <summary>
    /// Sends the numbers of all weapons to the game and gets older ones back (ADR 040). It never sends what the owner has not
    /// seen: first the list of what is different, then the button.
    /// </summary>
    public sealed class PublishWindow : EditorWindow
    {
        private const string Title = "Publish weapon numbers";
        private const int MostLines = 200;

        [SerializeField] private string _notes = string.Empty;

        private VisualElement _result, _versions;
        private Label _state;
        private VisualElement _controls;
        private string _token = string.Empty;

        [MenuItem("Tools/Publish Weapon Numbers", priority = 2)]
        private static void OpenFromMenu() => Open();

        public static PublishWindow Open()
        {
            var window = GetWindow<PublishWindow>(Title);
            window.minSize = new Vector2(620f, 560f);
            return window;
        }

        private static WeaponCatalog Catalog => ItemContentGenerator.LoadItems().Weapons;

        private void CreateGUI()
        {
            var root = rootVisualElement;
            root.Clear();
            root.style.paddingLeft = root.style.paddingRight = root.style.paddingTop = 8;
            var page = new ScrollView(ScrollViewMode.Vertical);
            page.style.flexGrow = 1;
            root.Add(page);
            _controls = page;

            page.Add(Where());
            var compare = ToolUi.Section("1. Compare", "Shows what is different between the numbers in the game and yours. Nothing is sent.");
            compare.Add(ToolUi.Row(ToolUi.Button("Compare", () => Run(Compare), primary: true)));
            _result = new VisualElement();
            compare.Add(_result);
            page.Add(compare);

            var older = ToolUi.Section("Older versions", "Every version is kept. You can put the numbers of one back into your weapons, and then change or publish them.");
            older.Add(ToolUi.Row(ToolUi.Button("Show the versions", () => Run(ShowVersions))));
            _versions = new VisualElement();
            older.Add(_versions);
            page.Add(older);

            _state = ToolUi.Note(string.Empty);
            _state.style.flexShrink = 0;
            root.Add(_state);
        }

        private VisualElement Where()
        {
            var box = ToolUi.Section("The game's computer", "These stay on this computer and are never saved in the project.");
            var problem = new Label();
            problem.style.color = ToolUi.Bad;
            problem.style.whiteSpace = WhiteSpace.Normal;
            var address = new TextField { isDelayed = true, value = PublishSettings.Address };
            address.RegisterValueChangedCallback(e =>
            {
                PublishSettings.Address = e.newValue;
                Forget();
                Check();
            });
            box.Add(ToolUi.Field("Address", address, "With the tunnel open: http://localhost:8001"));
            var name = new TextField { isDelayed = true, value = PublishSettings.Name };
            name.RegisterValueChangedCallback(e =>
            {
                PublishSettings.Name = e.newValue;
                Check();
            });
            box.Add(ToolUi.Field("Your name", name, "Stored with the version. No e-mail address."));
            if (PublishSettings.TokenIsFromOutside)
            {
                box.Add(ToolUi.Note($"The password comes from {PublishSettings.TokenVariable} on this computer."));
            }
            else
            {
                var token = new TextField { isPasswordField = true, value = _token };
                token.RegisterValueChangedCallback(e => _token = e.newValue);
                var kept = ToolUi.Note(string.Empty);
                box.Add(ToolUi.Field("Password", token, "CONTENT_ADMIN_TOKEN from infra/.env on the game's computer."));
                box.Add(ToolUi.Row(
                    ToolUi.Button("Remember it", () =>
                    {
                        PublishSettings.KeepToken(_token);
                        token.value = string.Empty;
                        Say();
                    }, "Keeps it in the settings of Unity on this computer."),
                    ToolUi.Button("Forget it", () =>
                    {
                        PublishSettings.KeepToken(null);
                        token.value = string.Empty;
                        Say();
                    }), kept));
                Say();

                void Say() => kept.text = PublishSettings.Token.Length > 0 ? "A password is remembered." : "No password is remembered.";
            }

            box.Add(problem);
            Check();
            return box;

            void Check() => problem.text = PublishSettings.AddressProblem(PublishSettings.Address) ?? PublishSettings.NameProblem(PublishSettings.Name) ?? string.Empty;
        }

        /// <summary>What was compared is not true any more.</summary>
        private void Forget()
        {
            _result?.Clear();
            _versions?.Clear();
        }

        /// <summary>One thing at a time: the buttons wait until the answer is there.</summary>
        private async void Run(Func<ContentPublisher, Task> work)
        {
            var problem = PublishSettings.AddressProblem(PublishSettings.Address);
            if (problem != null)
            {
                _state.text = problem;
                return;
            }

            _controls.SetEnabled(false);
            _state.text = "Asking the game's computer...";
            try
            {
                using var api = new ContentPublisher(PublishSettings.Address);
                await work(api);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                _state.text = "This did not work. The console says why.";
            }
            finally
            {
                _controls.SetEnabled(true);
            }
        }

        // ------------------------------------------------------------------ comparing and publishing

        private async Task Compare(ContentPublisher api)
        {
            _result.Clear();
            var answer = await api.Latest();
            if (answer.Value == null && !answer.IsNotThere)
            {
                _state.text = answer.Problem;
                return;
            }

            var catalog = Catalog;
            if (catalog == null)
            {
                _state.text = "There are no weapons. Use the menu Tools > Setup > Create Item Content.";
                return;
            }

            _state.text = string.Empty;
            var latest = answer.Value;
            var mine = ContentDifferences.Mine(catalog);
            var different = latest != null ? ContentDifferences.Between(latest, mine) : new List<ContentDifference>();
            if (latest == null)
            {
                _result.Add(ToolUi.Note("Nothing was published yet. Until now everybody plays with the numbers of the build."));
            }
            else
            {
                _result.Add(ToolUi.Note($"The last version is {Describe(latest.version)}"));
                if (catalog.Manifest != null && catalog.Manifest.VersionId != latest.version.id)
                {
                    _result.Add(ToolUi.Note("You did not publish or get this version here. If somebody else changed something, the list shows it as a change back: look at it well."));
                }

                AddList(_result, different, "Your numbers are the same. There is nothing to publish.");
            }

            var why = ContentChange.WhyNotPublish(catalog, latest);
            if (why.Count > 0)
            {
                var host = new VisualElement();
                ToolUi.ShowProblems(host, why, string.Empty);
                _result.Add(new Label("These have to be repaired before you can publish:"));
                _result.Add(host);
            }

            if (why.Count > 0 || latest != null && different.Count == 0)
            {
                return;
            }

            var notes = new TextField { value = _notes, multiline = true, maxLength = 4000 };
            notes.RegisterValueChangedCallback(e => _notes = e.newValue);
            _result.Add(ToolUi.Section("2. Publish", "What did you change, and why? You see it later in the list of versions."));
            _result.Add(notes);
            _result.Add(ToolUi.Row(ToolUi.Button("Publish these numbers", () => Run(a => Publish(a, latest?.version.id ?? 0, mine)), primary: true)));
        }

        private async Task Publish(ContentPublisher api, long basedOn, ContentSnapshotResponse seen)
        {
            var problem = PublishSettings.NameProblem(PublishSettings.Name) ?? (PublishSettings.Token.Length == 0 ? "Type the password first and click \"Remember it\"." : null);
            var catalog = Catalog;
            if (problem == null && ContentDifferences.Between(seen, ContentDifferences.Mine(catalog)).Count > 0)
            {
                problem = "You changed something after comparing. Compare again.";
            }

            if (problem != null)
            {
                _state.text = problem;
                return;
            }

            AssetDatabase.SaveAssets(); // what players get is what is in the files
            var request = WeaponContentMapper.ToPublishRequest(catalog, _notes, PublishSettings.Name);
            request.baseVersionId = basedOn;
            var answer = await api.Publish(request, PublishSettings.Token);
            if (answer.Value == null)
            {
                _state.text = string.Join("\n", answer.Details.Take(10).Prepend(answer.Problem));
                return;
            }

            var version = answer.Value.version;
            ContentChange.Remember(catalog, version);
            AssetDatabase.SaveAssets();
            Forget();
            _notes = string.Empty;
            _state.text = string.Empty;
            _result.Add(new Label($"Version {version.id} is published.") { style = { color = ToolUi.Good } });
            _result.Add(ToolUi.Note($"Players get it when the game server starts again with GAMESERVER_CONTENT_VERSION={version.id} in infra/.env. " +
                "With \"latest\" there, every start takes the newest version. An older number goes back to that version."));
        }

        // ------------------------------------------------------------------ older versions

        private async Task ShowVersions(ContentPublisher api)
        {
            _versions.Clear();
            var answer = await api.Versions();
            _state.text = answer.Problem ?? string.Empty;
            var versions = answer.Value?.versions ?? Array.Empty<ContentVersionDto>();
            if (answer.Value != null && versions.Length == 0)
            {
                _versions.Add(ToolUi.Note("Nothing was published yet."));
            }

            foreach (var version in versions)
            {
                var text = ToolUi.Note(Describe(version));
                text.style.flexGrow = text.style.flexShrink = 1;
                var different = new VisualElement();
                var id = version.id;
                _versions.Add(ToolUi.Row(text, ToolUi.Button("What is different?", () => Run(a => Look(a, id, different)))));
                _versions.Add(different);
            }
        }

        private async Task Look(ContentPublisher api, long id, VisualElement host)
        {
            host.Clear();
            var answer = await api.Version(id);
            var catalog = Catalog;
            _state.text = answer.Problem ?? string.Empty;
            if (answer.Value == null || catalog == null)
            {
                return;
            }

            var different = ContentDifferences.Between(ContentDifferences.Mine(catalog), answer.Value);
            AddList(host, different, "Your numbers are the same as in this version.");
            if (different.Any(d => d.Arrives == When.WithTheVersion))
            {
                host.Add(ToolUi.Row(ToolUi.Button($"Put the numbers of version {id} into my weapons", () =>
                {
                    var problems = ContentChange.Pull(catalog, answer.Value);
                    host.Clear();
                    WeaponCreatorWindow.ReloadAll();
                    _result.Clear();
                    _state.text = problems.Count > 0 ? string.Join("\n", problems)
                        : $"Your weapons have the numbers of version {id} now. Ctrl+Z takes it back. Players notice nothing until you publish.";
                }, "Names, types, models and sounds stay as they are.")));
            }
        }

        // ------------------------------------------------------------------ words

        private static void AddList(VisualElement host, List<ContentDifference> different, string allTheSame)
        {
            if (different.Count == 0)
            {
                host.Add(ToolUi.Note(allTheSame));
                return;
            }

            Part("Different numbers", When.WithTheVersion, null);
            Part("Only with the next build", When.WithTheNextBuild, "Names, models and sounds are part of the build. The numbers above work without it.");
            Part("Needs a new build first", When.BuildFirst, "A game server that was built before this cannot use the version. It then keeps the numbers of its build and says so in its log.");

            void Part(string title, When when, string help)
            {
                var lines = different.Where(d => d.Arrives == when).ToList();
                if (lines.Count == 0)
                {
                    return;
                }

                var box = ToolUi.Section($"{title} ({lines.Count})", help);
                foreach (var group in lines.Take(MostLines).GroupBy(d => d.Of))
                {
                    var head = new Label(group.Key);
                    head.style.unityFontStyleAndWeight = FontStyle.Bold;
                    box.Add(head);
                    foreach (var line in group)
                    {
                        var text = new Label($"{line.What}: {line.From}  →  {line.To}");
                        text.style.whiteSpace = WhiteSpace.Normal;
                        text.style.marginLeft = 12;
                        box.Add(text);
                    }
                }

                if (lines.Count > MostLines)
                {
                    box.Add(ToolUi.Note($"... and {lines.Count - MostLines} more."));
                }

                host.Add(box);
            }
        }

        private static string Describe(ContentVersionDto version)
        {
            var when = DateTime.TryParse(version.publishedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
                ? at.ToLocalTime().ToString("d MMMM yyyy, HH:mm", CultureInfo.InvariantCulture) : version.publishedAt;
            return $"version {version.id}, {when}, by {version.publishedBy}{(string.IsNullOrWhiteSpace(version.notes) ? "." : ": " + version.notes)}";
        }
    }
}
