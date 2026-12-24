using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Game.UI;
using Game.Weapons;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Admin.UI
{
    /// <summary>
    /// The page "Weapons" (ADR 045): the numbers of every weapon, changed here, published by the server, and played after a
    /// restart. Nothing here touches the running numbers; what is not sent yet is in <see cref="WeaponDraft"/>.
    /// </summary>
    public sealed partial class AdminPanel
    {
        internal const int NumbersPerColumn = 10;
        private const float WeaponPitch = 62f, NumberPitch = 43f, NumbersLeft = -370f, ColumnWide = 548f;
        private const float WaitForMore = 0.3f; // a quick row of clicks is worked out once
        private const int ShownProblems = 3, ShownChanges = 7, LongUnit = 14;

        /// <summary>It outlives the panel and the HUD.</summary>
        internal static readonly WeaponDraft Draft = new WeaponDraft();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ForgetDraft() => Draft.Clear();

        private sealed class WeaponLine
        {
            public int Index;
            public GameObject Mark;
            public Text Name, Changed;
        }

        private sealed class NumberLine
        {
            public GameObject Root;
            public Text Name, About;
            public UiNumber Control;
            public WeaponNumber Number;
        }

        private sealed class VersionLine
        {
            public GameObject Root;
            public Text Name, Time;
            public Button Back;
            public long Id;
        }

        private readonly List<WeaponLine> _weaponLines = new List<WeaponLine>();
        private readonly NumberLine[] _numberLines = new NumberLine[2 * NumbersPerColumn];
        private readonly VersionLine[] _versionLines = new VersionLine[AdminLimits.Versions];
        private GameObject _numbersRoot, _versionsRoot;
        private Text _versionText, _whyNotText, _weaponName, _hint, _summary, _summaryNow, _changesText, _result, _viewText;
        private Button _use, _back, _forgetAll, _toRestart;
        private Choice _publishIn;

        private int _weapon = -1;
        private byte _number; // the last one that was touched: the hint is about it
        private WeaponCatalog _shownCatalog;
        private int _shownDraft = -1;
        private bool _numbersAreOld = true, _versionsAreOld = true;
        private float _workOutAt = -1f; // the summary and the limits are slow
        private (int Weapon, byte Number, string Others) _roomOf;
        private (int Min, int Max) _room;
        private bool _hasRoom;

        private AdminVersions _shownVersions;
        private ushort _versionsNumber, _publishNumber;
        private AdminAnswer? _versionsAnswer;
        private WeaponChange[] _sent = Array.Empty<WeaponChange>();
        private bool _wasRestarting;
        private int _shownSeconds = -1;

        private static WeaponDefinition[] Weapons => WeaponCatalog.Active != null ? WeaponCatalog.Active.Weapons : Array.Empty<WeaponDefinition>();

        private WeaponDefinition ShownWeapon => _weapon >= 0 && _weapon < Weapons.Length ? Weapons[_weapon] : null;

        // ------------------------------------------------------------------ building

        private void BuildWeapons(Transform on)
        {
            _versionText = Words(on, Left, 346f, 1000f, 36f, 22, Color.white, TextAnchor.MiddleLeft);
            _toRestart = Button(on, "Go to the restart", 380f, 344f, 230f, () => ShowPage(ServerPage));
            _viewText = TextOf(Button(on, "Older versions", 622f, 344f, 236f, () => ShowOlder(!_versionsRoot.activeSelf)));
            _whyNotText = Words(on, Left, 300f, 1480f, 34f, 19, UiKit.Amber, TextAnchor.MiddleLeft);

            var list = ScrollAt("Weapon list", on, Left, 280f, 350f, 656f, WeaponPitch);
            for (var i = 0; i < Weapons.Length; i++)
            {
                if (Weapons[i] != null)
                {
                    _weaponLines.Add(NewWeaponLine(list, i));
                }
            }

            UiKit.SetListHeight(list, _weaponLines.Count * WeaponPitch);
            _numbersRoot = Part("Numbers", on);
            BuildNumbers(_numbersRoot.transform);
            _versionsRoot = Part("Versions", on);
            BuildVersions(_versionsRoot.transform);
            _versionsRoot.SetActive(false);

            _publishIn = ChoiceButton(on, NumbersLeft + 105f, -346f, 210f, AdminLimits.RestartSeconds.Count, i => $"restart after {AdminLimits.RestartSeconds[i]} s");
            _result = Words(on, 340f, -310f, 400f, 140f, 18, UiKit.Amber);
            if (_weaponLines.Count > 0)
            {
                ChooseWeapon(_weaponLines[0].Index);
            }
        }

        private static GameObject Part(string name, Transform on)
        {
            var part = new GameObject(name, typeof(RectTransform));
            part.transform.SetParent(on, false);
            return part;
        }

        private WeaponLine NewWeaponLine(RectTransform list, int index)
        {
            var back = Line(list, _weaponLines.Count, WeaponPitch, WeaponPitch - 4f);
            var left = -back.rectTransform.sizeDelta.x * 0.5f;
            UiKit.Clickable(back, () => ChooseWeapon(index));
            var mark = HudBuilder.Img("Mark", back.transform, UiKit.Amber);
            UiKit.Place(mark.rectTransform, left + 3f, 0f, 6f, WeaponPitch - 4f);
            var icon = HudBuilder.Img("Icon", back.transform, Color.white);
            icon.preserveAspect = true;
            icon.sprite = _context.Icon?.Invoke(Weapons[index].IconId);
            icon.enabled = icon.sprite != null;
            UiKit.Place(icon.rectTransform, left + 62f, 0f, 96f, 48f);
            var line = new WeaponLine
            {
                Index = index, Mark = mark.gameObject,
                Name = Words(back.transform, left + 120f, 11f, 206f, 28f, 20, Color.white, TextAnchor.MiddleLeft),
                Changed = Words(back.transform, left + 120f, -14f, 206f, 22f, 16, UiKit.Amber, TextAnchor.MiddleLeft),
            };
            line.Name.text = WeaponWords.Name(Weapons[index]);
            return line;
        }

        private void BuildNumbers(Transform on)
        {
            _weaponName = Words(on, NumbersLeft, 260f, 460f, 36f, 26, Color.white, TextAnchor.MiddleLeft);
            _back = Button(on, "Back to the running numbers", 575f, 260f, 330f, () => Draft.Forget(_weapon));
            UiKit.Place((RectTransform)_back.transform, 575f, 260f, 330f, 38f);
            for (var i = 0; i < _numberLines.Length; i++)
            {
                _numberLines[i] = NewNumberLine(on, NumbersLeft + i / NumbersPerColumn * (ColumnWide + 14f), 218f - i % NumbersPerColumn * NumberPitch);
            }

            _hint = Words(on, NumbersLeft, -212f, 1110f, 42f, 17, UiKit.Quiet, TextAnchor.MiddleLeft);
            _summary = Words(on, NumbersLeft, -250f, 690f, 26f, 19, Color.white, TextAnchor.MiddleLeft);
            _summaryNow = Words(on, NumbersLeft, -276f, 690f, 24f, 17, UiKit.Quiet, TextAnchor.MiddleLeft);
            _changesText = Words(on, NumbersLeft, -303f, 690f, 24f, 17, UiKit.Amber, TextAnchor.MiddleLeft);
            _use = UiKit.Button("Use these numbers", on, UiKit.Main, _context.Font, AskPublish);
            UiKit.Place((RectTransform)_use.transform, NumbersLeft + 335f, -346f, 230f, 48f);
            _forgetAll = Button(on, "Forget all changes", NumbersLeft + 575f, -346f, 230f, Draft.Clear);
        }

        private NumberLine NewNumberLine(Transform on, float left, float y)
        {
            var back = HudBuilder.Img("Number", on, new Color(1f, 1f, 1f, 0.04f));
            UiKit.Place(back.rectTransform, left + ColumnWide * 0.5f, y, ColumnWide, NumberPitch - 5f);
            const float edge = -ColumnWide * 0.5f;
            var line = new NumberLine
            {
                Root = back.gameObject,
                Name = Words(back.transform, edge + 10f, 0f, 212f, 36f, 18, Color.white, TextAnchor.MiddleLeft),
                About = Words(back.transform, edge + 412f, 0f, 132f, 36f, 15, UiKit.Quiet, TextAnchor.MiddleLeft),
            };
            line.Control = new UiNumber("Control", back.transform, 176f, NumberPitch - 7f, 9, _context.Font, by => Press(line.Number, by), text => Type(line.Number, text));
            UiKit.Place(line.Control.Root, edge + 316f, 0f, 176f, NumberPitch - 7f);
            return line;
        }

        private void BuildVersions(Transform on)
        {
            Words(on, NumbersLeft, 260f, 1110f, 36f, 26, Color.white, TextAnchor.MiddleLeft).text = "The newest versions";
            for (var i = 0; i < _versionLines.Length; i++)
            {
                var line = _versionLines[i] = new VersionLine();
                var back = HudBuilder.Img("Version", on, UiKit.Plain);
                UiKit.Place(back.rectTransform, NumbersLeft + 555f, 214f - i * 47f, 1110f, 43f);
                line.Root = back.gameObject;
                line.Name = Words(back.transform, -540f, 0f, 400f, 36f, 20, Color.white, TextAnchor.MiddleLeft);
                line.Time = Words(back.transform, -130f, 0f, 320f, 36f, 18, UiKit.Quiet, TextAnchor.MiddleLeft);
                line.Back = UiKit.Button("Go back", back.transform, UiKit.Raised, _context.Font, () => AskBack(line.Id));
                UiKit.Place((RectTransform)line.Back.transform, 400f, 0f, 300f, 37f);
            }
        }

        // ------------------------------------------------------------------ changing

        private void ChooseWeapon(int index)
        {
            (_weapon, _number, _hasRoom, _numbersAreOld) = (index, 0, false, true);
            Set(_summary, "..."); // those of the weapon before would look like this one's
            Set(_summaryNow, string.Empty);
            ShowOlder(false);
        }

        private void ShowOlder(bool isOlder)
        {
            _versionsRoot.SetActive(isOlder);
            _numbersRoot.SetActive(!isOlder);
            _viewText.text = isOlder ? "Back to the numbers" : "Older versions";
            _versionsAreOld = true;
        }

        private void Press(WeaponNumber number, int by)
        {
            if (number != null && ShownWeapon != null)
            {
                Change(number, WeaponTuning.Value(_weapon, Draft.Changes, number) + by * number.Step);
            }
        }

        private void Type(WeaponNumber number, string text)
        {
            if (number != null && ShownWeapon != null && number.TryRead(text, out var value) && value != WeaponTuning.Value(_weapon, Draft.Changes, number))
            {
                Change(number, value);
            }

            _numbersAreOld = true; // nonsense, or more than there may be: show what counts
        }

        private void Change(WeaponNumber number, int value)
        {
            Touch(number);
            ShowResult(string.Empty);
            Draft.Set(_weapon, number, Mathf.Clamp(value, number.Min, number.Max));

            // One number can push another ("Full damage up to" and where the lowest begins). The draft holds what the page shows:
            // the server refuses a number that does not come out as it was sent.
            var mine = Draft.Changes.Where(c => c.Weapon == _weapon).ToArray();
            foreach (var change in mine)
            {
                var other = WeaponTuning.Find(change.Number);
                Draft.Set(_weapon, other, WeaponTuning.Value(_weapon, mine, other));
            }
        }

        private void Touch(WeaponNumber number)
        {
            if (_number != number.Key)
            {
                (_number, _hasRoom, _workOutAt) = (number.Key, false, _now + WaitForMore);
                ShowHint();
            }
        }

        private void AskPublish()
        {
            var changes = Draft.Changes.ToArray();
            if (changes.Length == 0 || WeaponCatalog.Active == null)
            {
                return;
            }

            var lines = changes.Take(ShownChanges).Select(c => AdminWords.Of(c, WeaponCatalog.Active)).ToList();
            if (changes.Length > ShownChanges)
            {
                lines.Add($"and {changes.Length - ShownChanges} more");
            }

            var seconds = AdminLimits.RestartSeconds[_publishIn.Index];
            AskFirst($"Use these numbers? The server starts again after {seconds} seconds.\n{AdminWords.RestartMeans}\n\n{string.Join("\n", lines)}",
                "Yes, use them and restart", () =>
                {
                    _sent = changes;
                    Publish("New weapon numbers", new AdminRequest
                    {
                        Action = AdminAction.Publish, Seen = RunningWeapons.Version, Seconds = (byte)seconds, Changes = changes,
                    });
                });
        }

        private void AskBack(long version)
        {
            var seconds = AdminLimits.RestartSeconds[_publishIn.Index];
            AskFirst($"Go back to the numbers of version {version}? They become a new version, and the server starts again after {seconds} seconds.\n" +
                     AdminWords.RestartMeans + (Draft.Changes.Count > 0 ? "\n\nThe changes you have not used yet stay on this page." : string.Empty),
                "Yes, go back and restart", () =>
                {
                    _sent = Array.Empty<WeaponChange>();
                    Publish($"Back to version {version}", new AdminRequest
                    {
                        Action = AdminAction.BackTo, Seen = RunningWeapons.Version, Seconds = (byte)seconds, Version = version,
                    });
                });
        }

        private void Publish(string what, in AdminRequest request)
        {
            _publishNumber = Ask(what, request);
            ShowResult("The server checks the numbers ...");
            _versionsAreOld = true;
        }

        private void OnPublishAnswered(ushort number, AdminAnswer answer)
        {
            if (number != _publishNumber || number == 0)
            {
                return;
            }

            _publishNumber = 0;
            var report = _admin.Report != null && _admin.Report.Number == number ? _admin.Report : null;
            if (answer == AdminAnswer.Done || answer == AdminAnswer.Later)
            {
                Draft.Forget(_sent);
                var version = report != null && report.Published > 0 ? $"Version {report.Published} is saved. " : string.Empty;
                ShowResult(version + (answer == AdminAnswer.Done ? "The server starts again and then plays it. You can stop the countdown on the page Server."
                    : Sentence(AdminWords.Of(answer))));
            }
            else
            {
                var problems = report?.Problems ?? Array.Empty<string>();
                var more = problems.Count > ShownProblems ? $"\nand {problems.Count - ShownProblems} more" : string.Empty;
                ShowResult("Not used: " + AdminWords.Of(answer) + string.Concat(problems.Take(ShownProblems).Select(p => "\n" + p)) + more);
            }

            AskVersions();
        }

        private static string Sentence(string words) => words.Length == 0 ? words : char.ToUpperInvariant(words[0]) + words.Substring(1);

        private void ShowResult(string text)
        {
            if (_result != null)
            {
                Set(_result, text);
            }
        }

        // ------------------------------------------------------------------ what the server plays

        private void AskVersions()
        {
            if (_canvas != null && IsOpen && _shownPage == WeaponsPage)
            {
                (_versionsAnswer, _versionsAreOld) = (null, true);
                _versionsNumber = _admin.Send(new AdminRequest { Action = AdminAction.Versions });
            }
        }

        private void OnVersionsAnswered(ushort number, AdminAnswer answer)
        {
            if (number == _versionsNumber && number != 0)
            {
                (_versionsNumber, _versionsAnswer, _versionsAreOld) = (0, answer, true);
            }
        }

        /// <summary>Why the server would refuse new numbers now; empty = nothing is known against it.</summary>
        /// <param name="isUseless">Changing something makes no sense either, because this server can never take it.</param>
        private string WhyNot(out bool isUseless)
        {
            var versions = _admin.Versions;
            isUseless = true;
            if (Weapons.Length == 0)
            {
                return "This game has no weapons.";
            }

            if (_versionsAnswer == AdminAnswer.NoAccounts || _versionsAnswer == AdminAnswer.OldApi)
            {
                return "New numbers cannot be used here: " + AdminWords.Of(_versionsAnswer.Value);
            }

            if (versions != null && versions.Asked != WeaponVersionLoader.Latest)
            {
                return "New numbers cannot be used here: " + AdminWords.Of(AdminAnswer.NotLatest);
            }

            isUseless = false;
            return versions == null ? "Asking the server which numbers it plays ..."
                : ClientNews.Local.IsRestarting ? "The server starts again soon. New numbers can be used after that."
                : versions.Newest < 0 ? "Not now: " + AdminWords.Of(_versionsAnswer ?? AdminAnswer.NoAnswer)
                : versions.Newest != versions.Running ? Sentence(AdminWords.Of(AdminAnswer.Outdated))
                : string.Empty;
        }

        // ------------------------------------------------------------------ what it shows

        private void RefreshWeapons()
        {
            if (_shownPage != WeaponsPage)
            {
                return;
            }

            if (_shownCatalog != WeaponCatalog.Active)
            {
                _shownCatalog = WeaponCatalog.Active;
                Draft.Tidy(); // the server came back with other numbers
                ShowResult(string.Empty);
                (_numbersAreOld, _hasRoom) = (true, false);
            }

            if (_wasRestarting != ClientNews.Local.IsRestarting)
            {
                _wasRestarting = ClientNews.Local.IsRestarting;
                _versionsAreOld = true;
                if (!_wasRestarting)
                {
                    ShowResult(string.Empty); // it promised a restart: that is over, or was stopped
                }
            }

            if (_shownDraft != Draft.Version || _numbersAreOld)
            {
                (_shownDraft, _numbersAreOld, _versionsAreOld, _workOutAt) = (Draft.Version, false, true, _now + WaitForMore);
                ShowNumbers();
            }

            if (_versionsAreOld || _shownVersions != _admin.Versions)
            {
                (_versionsAreOld, _shownVersions) = (false, _admin.Versions);
                ShowVersions();
            }

            foreach (var line in _numberLines)
            {
                if (line.Number != null && line.Control.Field.isFocused)
                {
                    Touch(line.Number); // what one should know comes before the typing
                }
            }

            if (_workOutAt >= 0f && _now >= _workOutAt)
            {
                _workOutAt = -1f;
                WorkOut();
            }
        }

        private void ShowNumbers()
        {
            foreach (var line in _weaponLines)
            {
                var count = Draft.CountOf(line.Index);
                line.Mark.SetActive(line.Index == _weapon);
                Set(line.Changed, count > 0 ? AdminWords.Count(count, "change") : string.Empty);
            }

            var weapon = ShownWeapon;
            _weaponName.text = weapon != null ? WeaponWords.Name(weapon) : string.Empty;
            var numbers = weapon != null ? WeaponTuning.On(weapon) : new List<WeaponNumber>();
            for (var i = 0; i < _numberLines.Length; i++)
            {
                var line = _numberLines[i];
                line.Number = i < numbers.Count ? numbers[i] : null;
                line.Root.SetActive(line.Number != null);
                if (line.Number == null)
                {
                    continue;
                }

                var (value, running) = (WeaponTuning.Value(_weapon, Draft.Changes, line.Number), line.Number.Get(weapon));
                line.Name.text = line.Number.NameOn(weapon);
                line.Control.Show(line.Number.Bare(value));
                var unit = line.Number.Unit.Trim();
                var hasRoom = unit.Length > 0 && unit.Length <= LongUnit; // three lines could not be read; the hint has the unit too
                line.About.text = value == running ? unit : (hasRoom ? unit + "\n" : string.Empty) + "now " + line.Number.Bare(running);
                line.About.color = value == running ? UiKit.Quiet : UiKit.Amber;
            }

            var all = Draft.Changes.Count;
            Set(_changesText, all == 0 ? "Nothing is changed yet."
                : all > AdminLimits.Changes ? $"{all} changes are too many at once: at most {AdminLimits.Changes}."
                : $"{AdminWords.Count(all, "change")} on {AdminWords.Count(Draft.Weapons(), "weapon")}, not used yet.");
            Enable(_back, Draft.CountOf(_weapon) > 0);
            Enable(_forgetAll, all > 0);
            ShowHint();
        }

        private void ShowVersions()
        {
            var versions = _admin.Versions;
            var why = WhyNot(out var isUseless);
            var running = versions?.Running ?? RunningWeapons.Version;
            var at = versions?.List.FirstOrDefault(v => v.Id == running).PublishedAt ?? 0;
            Set(_versionText, running == 0 ? "This server plays the weapon numbers of the build. No published version is in use."
                : $"This server plays version {running} of the weapon numbers" + (at > 0 ? $", published {AdminWords.Time(at)}." : "."));
            Set(_whyNotText, why);
            var isFree = why.Length == 0 && _publishNumber == 0;
            Enable(_use, isFree && Draft.Changes.Count > 0 && Draft.Changes.Count <= AdminLimits.Changes);
            _toRestart.gameObject.SetActive(versions != null && !isUseless && versions.Newest >= 0 && versions.Newest != versions.Running && !ClientNews.Local.IsRestarting);
            foreach (var line in _numberLines)
            {
                line.Control.Enable(!isUseless);
            }

            for (var i = 0; i < _versionLines.Length; i++)
            {
                var line = _versionLines[i];
                var isThere = versions != null && i < versions.List.Count;
                line.Root.SetActive(isThere);
                if (!isThere)
                {
                    continue;
                }

                var version = versions.List[i];
                line.Id = version.Id;
                line.Name.text = "Version " + version.Id.ToString(CultureInfo.InvariantCulture) +
                                 (version.Id == versions.Running ? ", plays now" : version.Id == versions.Newest ? ", the newest" : string.Empty);
                line.Time.text = AdminWords.Time(version.PublishedAt);
                TextOf(line.Back).text = "Go back to version " + version.Id.ToString(CultureInfo.InvariantCulture);
                Enable(line.Back, isFree && version.Id != versions.Running);
            }
        }

        /// <summary>The slow part, after a short pause: hits to kill, and how far the touched number can go.</summary>
        private void WorkOut()
        {
            if (ShownWeapon == null)
            {
                return;
            }

            var now = WeaponTuning.Summary(_weapon, Array.Empty<WeaponChange>());
            var isChanged = Draft.CountOf(_weapon) > 0;
            Set(_summary, (isChanged ? "With your changes: " : "Now: ") + (isChanged ? WeaponTuning.Summary(_weapon, Draft.Changes) : now));
            Set(_summaryNow, isChanged ? "In the game now: " + now : "Without a vest.");

            var number = _number != 0 ? WeaponTuning.Find(_number) : null;
            if (number == null || !number.IsOn(ShownWeapon))
            {
                return;
            }

            // Only the other numbers set the limits, so pressing + again and again asks once.
            var others = Draft.Without(_weapon, _number);
            var of = (_weapon, _number, string.Join(";", others.Where(c => c.Weapon == _weapon).Select(c => $"{c.Number}={c.Value}")));
            if (!_hasRoom || _roomOf != of)
            {
                (_roomOf, _room, _hasRoom) = (of, WeaponTuning.Room(_weapon, others, number), true);
            }

            ShowHint();
        }

        private void ShowHint()
        {
            var weapon = ShownWeapon;
            var number = _number != 0 ? WeaponTuning.Find(_number) : null;
            if (weapon == null || number == null || !number.IsOn(weapon))
            {
                Set(_hint, "Press + and -, or type a number. Nothing changes in the game before you use the numbers.");
                _hint.color = UiKit.Quiet;
                return;
            }

            var value = WeaponTuning.Value(_weapon, Draft.Changes, number);
            var isOut = _hasRoom && (value < _room.Min || value > _room.Max);
            var room = !_hasRoom ? string.Empty
                : (isOut ? " This does not work: with the other numbers of this weapon it can be " : " With the other numbers of this weapon it can be ") +
                  $"{number.Bare(_room.Min)} to {number.Show(_room.Max)}.";
            Set(_hint, $"{number.NameOn(weapon)}: {(number.Hint + room).Trim()}");
            _hint.color = isOut ? UiKit.Amber : UiKit.Quiet;
        }
    }
}
