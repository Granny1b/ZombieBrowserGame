using Game.Core;
using Game.Net;
using Game.Player;
using UnityEngine;

namespace Game.UI
{
    /// <summary>
    /// Minimal IMGUI connection panel (top-left, under the frame stats). Interactive mode (editor/desktop without
    /// arguments): address field plus Host / Server / Connect, and Disconnect while running. Client modes
    /// (WebGL page, <c>-connect</c>): status only (development builds), the bootstrap connects and reconnects by itself. While a
    /// reconnect is pending it shows the countdown (interactive mode can stop it).
    /// Not created on the dedicated server or in batch mode (bots).
    /// </summary>
    public sealed class NetConnectPanel : MonoBehaviour
    {
        private const float X = 10f, Y = 36f, Width = 320f;

        private string _address;
        private GUIStyle _label;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            if (GameInfo.IsDedicatedServer || Application.isBatchMode)
            {
                return;
            }

            var go = new GameObject(nameof(NetConnectPanel));
            DontDestroyOnLoad(go);
            go.AddComponent<NetConnectPanel>();
        }

        private void Awake()
        {
            var config = EnvironmentConfig.TryLoad();
            _address = config != null && config.Active != null && !string.IsNullOrWhiteSpace(config.Active.GameServerUrl)
                ? config.Active.GameServerUrl
                : LaunchOptions.DefaultBotConnectUrl;
        }

        /// <summary>Where the panel is drawn; empty when it is not.</summary>
        internal static Rect Area(bool shown, bool technical) => shown ? new Rect(X, Y, Width, technical ? 200f : 62f) : default;

        // Destroyed too: a panel that is gone must not keep its place from the clicks.
        private void OnDisable() => PlayerInputSampler.PanelArea = default;

        private void OnGUI()
        {
            var session = NetServices.Session;
            var launch = NetServices.Launch;
            var interactive = launch == null || launch.Mode == LaunchMode.Interactive;
            var technical = interactive || Debug.isDebugBuild; // an address and states say nothing to a player

            // Hide while playing with a captured mouse; Escape frees it and shows the panel again.
            var shown = session != null && Cursor.lockState != CursorLockMode.Locked && !PlayerInputSampler.ScreenOpen;
            var area = PlayerInputSampler.PanelArea = Area(shown, technical);
            if (!shown)
            {
                return;
            }

            _label ??= new GUIStyle(GUI.skin.label) { fontSize = 13, wordWrap = true, normal = { textColor = Color.white } };
            GUILayout.BeginArea(area, GUI.skin.box);
            if (technical)
            {
                GUILayout.Label(Status(session), _label);
            }

            var idle = session.ClientState == NetConnectionState.Stopped && session.ServerState == NetConnectionState.Stopped;
            var reconnect = NetServices.Reconnect;
            if (reconnect != null && reconnect.IsPending)
            {
                var seconds = Mathf.Max(0f, reconnect.NextAttemptTime - Time.unscaledTime);
                GUILayout.Label($"Reconnecting in {seconds:0}s (attempt {reconnect.Attempt}, {session.LastDisconnectReason})", _label);
                if (interactive && GUILayout.Button("Stop reconnecting"))
                {
                    NetServices.Join?.Leave();
                }
            }
            else if (interactive && idle)
            {
                _address = GUILayout.TextField(_address ?? string.Empty);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Host"))
                {
                    session.StartHost(launch?.Server ?? new ServerStartOptions());
                }

                if (GUILayout.Button("Server"))
                {
                    session.StartServer(launch?.Server ?? new ServerStartOptions());
                }

                if (GUILayout.Button("Connect"))
                {
                    if (NetEndpoint.TryParse(_address, out var endpoint, out var error))
                    {
                        NetServices.Join?.Play(endpoint);
                    }
                    else
                    {
                        Debug.LogWarning($"[Net] {error}");
                    }
                }

                GUILayout.EndHorizontal();
            }
            else if (interactive && GUILayout.Button("Disconnect"))
            {
                session.StopClient();
                session.StopServer();
            }

            if (GUILayout.Button("Settings"))
            {
                SettingsScreen.Open();
            }

            if (!idle)
            {
                GUILayout.Label("Click the game to look around, Esc to free the mouse.", _label);
            }

            GUILayout.EndArea();
        }

        private static string Status(INetworkSession session)
        {
            var text = $"Net: {session.Role}  client {session.ClientState}  server {session.ServerState}";
            if (session.ClientEndpoint.HasValue && session.ClientState != NetConnectionState.Stopped)
            {
                text += $"\n{session.ClientEndpoint.Value}";
            }
            else if (session.LastDisconnectReason != DisconnectReason.None)
            {
                text += $"\nlast disconnect: {session.LastDisconnectReason}";
            }

            return text;
        }
    }
}
