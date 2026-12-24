using System.Collections.Generic;
using System.Globalization;
using Game.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Admin.UI
{
    /// <summary>The page "Server" (ADR 045 D8): a line for everybody, the restart, and the bans and mutes that still last.</summary>
    public sealed partial class AdminPanel
    {
        private const float BanPitch = 58f;

        private sealed class BanLine
        {
            public GameObject Root;
            public Text Name, About;
            public AdminBan Ban;
        }

        private readonly List<BanLine> _banLines = new List<BanLine>();
        private UiTextField _message;
        private Text _restartText, _bansText;
        private Button _restart, _stop;
        private Choice _restartIn;
        private RectTransform _banList;
        private AdminBans _shownBans;
        private AdminAnswer? _bansAnswer;
        private ushort _bansNumber;
        private bool _bansAreOld = true;

        private void BuildServer(Transform on)
        {
            Title(on, "A message to everybody", Left, 344f, 26, Color.white);
            _message = UiKit.Field("Message", on, "It stands at the top of every screen for a few seconds", string.Empty, AdminLimits.MessageLength, _context.Font);
            UiKit.Place((RectTransform)_message.transform, Left + 610f, 296f, 1220f, 48f);
            _message.Submitted += _ => Send();
            Button(on, "Send to everybody", Right - 120f, 296f, 240f, Send);

            Title(on, "Start the server again", Left, 236f, 26, Color.white);
            _restartIn = ChoiceButton(on, Left + 105f, 188f, 210f, AdminLimits.RestartSeconds.Count, i => $"in {AdminLimits.RestartSeconds[i]} seconds");
            _restart = UiKit.Button("Restart the server", on, UiKit.Main, _context.Font, AskRestart);
            UiKit.Place((RectTransform)_restart.transform, Left + 345f, 188f, 250f, 48f);
            _stop = Button(on, "Stop the countdown", Left + 605f, 188f, 250f, () => Ask("Countdown", new AdminRequest { Action = AdminAction.StopRestart }));
            _restartText = Words(on, Left + 750f, 188f, 730f, 50f, 20, UiKit.Amber, TextAnchor.MiddleLeft);

            Title(on, "Bans and mutes that still last", Left, 126f, 26, Color.white);
            _bansText = Words(on, Left + 400f, 126f, 850f, 40f, 18, UiKit.Quiet, TextAnchor.MiddleLeft);
            Button(on, "Ask again", Right - 90f, 126f, 180f, AskBans);
            _banList = ScrollAt("Ban list", on, Left, 94f, Right - Left, 474f, BanPitch);
        }

        // ------------------------------------------------------------------ message and restart

        private void Send()
        {
            if (!string.IsNullOrWhiteSpace(_message.text))
            {
                Ask("Message", new AdminRequest { Action = AdminAction.Say, Text = _message.text });
            }
        }

        /// <summary>Everybody has read it. One that was refused stays in the field.</summary>
        private void ForgetMessage()
        {
            if (_message != null)
            {
                _message.text = string.Empty;
            }
        }

        private void AskRestart()
        {
            var seconds = AdminLimits.RestartSeconds[_restartIn.Index];
            AskFirst($"Start the server again in {seconds} seconds?\n\n{AdminWords.RestartMeans}", "Yes, restart it",
                () => Ask("Restart", new AdminRequest { Action = AdminAction.Restart, Seconds = (byte)seconds }));
        }

        // ------------------------------------------------------------------ bans

        private void AskBans()
        {
            if (_canvas != null && IsOpen && _shownPage == ServerPage)
            {
                (_bansAnswer, _bansAreOld) = (null, true);
                _bansNumber = _admin.Send(new AdminRequest { Action = AdminAction.Bans });
            }
        }

        private void OnBansAnswered(ushort number, AdminAnswer answer)
        {
            if (number == _bansNumber && number != 0)
            {
                (_bansNumber, _bansAnswer, _bansAreOld) = (0, answer, true);
            }
        }

        private void AskEnd(AdminBan ban)
        {
            var name = AdminWords.NameOf(ban);
            AskFirst(ban.IsMute ? $"End the mute of {name}?\n\nThis player can write in the chat again at once."
                    : $"End the ban of {name}?\n\nThis player can come into the game again at once.", "Yes, end it",
                () => Ask($"End the {(ban.IsMute ? "mute" : "ban")} of {name}", new AdminRequest
                {
                    Action = AdminAction.EndBan, Account = ban.Account, On = !ban.IsMute,
                }));
        }

        // ------------------------------------------------------------------ what it shows

        private void RefreshServer()
        {
            if (_shownPage != ServerPage)
            {
                return;
            }

            var isRestarting = ClientNews.Local.TryGetRestart(_now, out var seconds);
            if (!isRestarting)
            {
                seconds = -2; // not -1: that is "not shown yet"
            }

            if (seconds != _shownSeconds)
            {
                _shownSeconds = seconds;
                Enable(_restart, !isRestarting);
                Enable(_stop, isRestarting);
                _restartText.text = !isRestarting ? "Characters, things and missions are saved first."
                    : seconds > 0 ? $"The server starts again in {seconds.ToString(CultureInfo.InvariantCulture)} s."
                    : "The server starts again as soon as everything is saved.";
                _restartText.color = isRestarting ? UiKit.Amber : UiKit.Quiet;
            }

            if (_bansAreOld || _shownBans != _admin.Bans)
            {
                (_bansAreOld, _shownBans) = (false, _admin.Bans);
                ShowBans();
            }
        }

        private void ShowBans()
        {
            var bans = _admin.Bans;
            var count = bans?.List.Count ?? 0;
            _bansText.text = _bansAnswer.HasValue && _bansAnswer != AdminAnswer.Done ? Sentence(AdminWords.Of(_bansAnswer.Value))
                : bans == null ? "Asking the server ..."
                : count == 0 ? "There are none."
                : bans.More ? $"The newest {count}. There are more."
                : string.Empty;
            for (var i = _banLines.Count; i < count; i++)
            {
                _banLines.Add(NewBanLine(i));
            }

            for (var i = 0; i < _banLines.Count; i++)
            {
                var line = _banLines[i];
                line.Root.SetActive(i < count);
                if (i < count)
                {
                    line.Ban = bans.List[i];
                    line.Name.text = AdminWords.NameOf(line.Ban);
                    line.About.text = AdminWords.About(line.Ban);
                }
            }

            UiKit.SetListHeight(_banList, count * BanPitch);
        }

        private BanLine NewBanLine(int index)
        {
            var back = Line(_banList, index, BanPitch, BanPitch - 4f);
            var wide = back.rectTransform.sizeDelta.x;
            var left = -wide * 0.5f + 14f;
            var line = new BanLine
            {
                Root = back.gameObject,
                Name = Words(back.transform, left, 11f, wide - 180f, 28f, 20, Color.white, TextAnchor.MiddleLeft),
                About = Words(back.transform, left, -14f, wide - 180f, 22f, 16, UiKit.Quiet, TextAnchor.MiddleLeft),
            };
            var end = UiKit.Button("End it", back.transform, UiKit.Raised, _context.Font, () => AskEnd(line.Ban));
            UiKit.Place((RectTransform)end.transform, wide * 0.5f - 78f, 0f, 140f, 42f);
            return line;
        }
    }
}
