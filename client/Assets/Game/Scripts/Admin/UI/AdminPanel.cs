using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Game.Net;
using Game.Player;
using Game.UI;
using Game.Zombies;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Scripting;

// Nothing references this assembly: it registers itself, so the linker has to be told to keep it.
[assembly: AlwaysLinkAssembly]
[assembly: InternalsVisibleTo("Game.Tests.Admin")]

namespace Game.Admin.UI
{
    /// <summary>
    /// The admin panel (ADR 017): F10, or the key left of 1, opens and closes it. It only asks; that others do not see it is
    /// tidiness, not protection. How it is built is in <c>AdminPanel.Build.cs</c>.
    /// </summary>
    public sealed partial class AdminPanel : IHudPart, IGameScreen
    {
        private const float NoticeSeconds = 6f;
        private const float ConfirmSeconds = 3f;
        private const float ThinkSeconds = 0.4f;
        private const float AnswerSeconds = 15f; // a mute or ban goes to the account service and back

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Register()
        {
            HudParts.Register(() => new AdminPanel(ClientAdmin.Local));
            MapActions.Register(new AdminMapAction());
        }

        /// <summary>What was asked, until its answer is here.</summary>
        private static readonly Dictionary<ushort, (string What, AdminAction Action, float Until)> Asked =
            new Dictionary<ushort, (string, AdminAction, float)>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => Asked.Clear();

        private readonly ClientAdmin _admin;
        private readonly List<AdminPlayerInfo> _players = new List<AdminPlayerInfo>();
        private readonly List<AdminPlayerInfo> _next = new List<AdminPlayerInfo>();
        private readonly List<ushort> _late = new List<ushort>();
        private Guid _chosen;
        private int _page;
        private int _shownVersion = -1;
        private string _noticeText = string.Empty;
        private float _noticeUntil;
        private bool _wasAdmin;
        private float _now;

        public AdminPanel(ClientAdmin admin) => _admin = admin;

        public bool IsOpen => ReferenceEquals(GameScreens.Current, this);

        /// <summary>Sends a request and shows its answer later, with the panel open or closed.</summary>
        public static void Ask(string what, in AdminRequest request) =>
            Asked[ClientAdmin.Local.Send(request)] = (what, request.Action, Time.unscaledTime + AnswerSeconds);

        public void Build(HudContext context)
        {
            _context = context;
            BuildLines();
            _admin.Answered += OnAnswered;
        }

        public void Dispose()
        {
            _admin.Answered -= OnAnswered;
            GameScreens.Close(this, false);
            UiEvents.Need(this, false);
        }

        public void Update(in HudFrame frame)
        {
            _now = frame.Now;
            var isAdmin = ClientPlayers.LocalRole == PlayerRole.Admin;
            var keyboard = Keyboard.current;
            var key = keyboard != null && (keyboard.f10Key.wasPressedThisFrame || keyboard.backquoteKey.wasPressedThisFrame) &&
                      !PlayerInputSampler.TypedThisFrame;
            if (IsOpen)
            {
                var escape = keyboard != null && keyboard.escapeKey.wasPressedThisFrame && !PlayerInputSampler.TypedThisFrame;
                if (!isAdmin || key || escape)
                {
                    GameScreens.Close(this, isAdmin);
                }
            }
            else if (key && isAdmin && frame.KeysAreFree)
            {
                Open();
            }

            if (!isAdmin)
            {
                Asked.Clear(); // another connection, or the role has gone: nobody answers any more
                if (_wasAdmin)
                {
                    _admin.Clear();
                }
            }

            if (isAdmin != _wasAdmin)
            {
                BrowserKey.Keep(isAdmin);
            }

            _wasAdmin = isAdmin;

            if (IsOpen)
            {
                Refresh();
            }

            foreach (var asked in Asked)
            {
                if (_now >= asked.Value.Until)
                {
                    _late.Add(asked.Key);
                }
            }

            foreach (var number in _late)
            {
                Tell($"{Asked[number].What}: no answer from the server.");
                Asked.Remove(number);
            }

            _late.Clear();
            ShowLines(isAdmin);
        }

        internal void Open()
        {
            BuildPanel();
            _shownVersion = -1;
            _canvas.gameObject.SetActive(true);
            GameScreens.Open(this);
            UiEvents.Need(this, true);
            _admin.Send(new AdminRequest { Action = AdminAction.Watch, On = true });
            if (_chosen != Guid.Empty)
            {
                Look(); // the server forgets it with every connection
            }
        }

        /// <summary>The numbers of the chosen player come with every list from now on.</summary>
        private void Look() => _admin.Send(new AdminRequest { Action = AdminAction.Look, Player = _chosen });

        public void OnClosed()
        {
            _canvas.gameObject.SetActive(false);
            NotSure();
            UiEvents.Need(this, false);
            _admin.Send(new AdminRequest { Action = AdminAction.Watch });
        }

        private void OnAnswered(ushort number, AdminAnswer answer)
        {
            if (Asked.Remove(number, out var asked))
            {
                Tell($"{asked.What}: {AdminWords.Of(answer, asked.Action)}");
            }
        }

        private void Tell(string text) => (_noticeText, _noticeUntil) = (text, Time.unscaledTime + NoticeSeconds);

        private void AskAbout(AdminAction action, string what, int minutes = 0)
        {
            if (!TryGetChosen(out var player))
            {
                return;
            }

            Ask($"{what} {player.Name}", new AdminRequest
            {
                Action = action, Player = player.Character, Minutes = minutes, Reason = _reason != null ? _reason.text : string.Empty,
            });
        }

        private bool TryGetChosen(out AdminPlayerInfo player)
        {
            foreach (var one in _players)
            {
                if (one.Character == _chosen)
                {
                    player = one;
                    return true;
                }
            }

            player = default;
            return false;
        }

        private static ZombieDefinition[] Zombies => ZombieCatalog.Active != null ? ZombieCatalog.Active.Definitions : Array.Empty<ZombieDefinition>();
    }
}
