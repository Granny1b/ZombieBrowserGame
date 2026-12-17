using Game.Account;
using Game.Core;
using Game.Net;
using Game.UI;
using UnityEngine;
using UnityEngine.Scripting;

// Nothing references this assembly: it installs itself, so the linker has to be told to keep it.
[assembly: AlwaysLinkAssembly]

namespace Game.Social.UI
{
    /// <summary>Puts the friends and the party into the menu and on the HUD, and turns the clock of the <see cref="SocialClient"/>.</summary>
    internal sealed class SocialHost : MonoBehaviour
    {
        private static SocialClient _client;

        /// <summary>Null without accounts: a direct connection, the editor.</summary>
        public static SocialClient Client
        {
            get
            {
                if (_client == null && AccountHost.Active != null && NetServices.Join != null)
                {
                    _client = new SocialClient(AccountHost.Active, NetServices.Join, () => Time.realtimeSinceStartup);
                }

                return _client;
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => _client = null;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Register()
        {
            if (GameInfo.IsDedicatedServer || Application.isBatchMode)
            {
                return;
            }

            HudParts.Register(() => new PartyHud());
            AccountMenu.Side = () => Client != null ? new LobbySide(Client) : null;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            if (GameInfo.IsDedicatedServer || Application.isBatchMode)
            {
                return;
            }

            var host = new GameObject(nameof(SocialHost));
            DontDestroyOnLoad(host);
            host.AddComponent<SocialHost>();
        }

        private void Update() => Client?.Tick();

        private void OnDestroy()
        {
            _client?.Close();
            _client = null;
        }
    }

    /// <summary>The lobby (ADR 019 G2): the friends left and the party right of the characters, and going in when the party starts.</summary>
    internal sealed class LobbySide : IMenuSide
    {
        private const float Beside = AccountMenu.CharactersWidth * 0.5f + 20f + SocialPanels.Width * 0.5f;

        private readonly SocialClient _client;
        private IMenuDoor _door;
        private SocialPanels _panels;

        public LobbySide(SocialClient client) => _client = client;

        public void Build(RectTransform place, Font font, IMenuDoor door)
        {
            _door = door;
            _panels = new SocialPanels(_client, place, font, door, -Beside, Beside, -40f);
        }

        public void Update(bool isShown)
        {
            if (_client.WantsToGo && _door.IsFree)
            {
                _client.Went();
                _door.GoIn(true);
                return;
            }

            if (isShown)
            {
                _panels.Update();
            }
        }
    }
}
