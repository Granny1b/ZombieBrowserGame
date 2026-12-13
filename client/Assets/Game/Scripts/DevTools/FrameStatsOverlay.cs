using System.Globalization;
using System.Text;
using Game.Core;
using Game.Net;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Game.DevTools
{
    /// <summary>
    /// Smoothed FPS / frame-time readout in the top-left corner, to keep an eye on the WebGL budgets while testing.
    /// Created automatically in editor play mode and Development builds (<see cref="Debug.isDebugBuild"/>);
    /// never in release builds or on the dedicated server. Toggle with F3.
    /// While a network session runs, a net block in the top-right corner shows (from <see cref="NetServices"/>):
    /// connection state, RTT, packet loss ("n/a (TCP)" on WebSocket), messages received per second (the snapshot
    /// rate) next to the tick rate, last/mean prediction error and reconcile corrections, and bytes in/out per second
    /// (transport payload). On a server or host it adds the server's totals.
    /// </summary>
    public sealed class FrameStatsOverlay : MonoBehaviour
    {
        private const float SmoothingSeconds = 0.5f;
        private const float NetRefreshSeconds = 0.25f;
        private const float NetWidth = 420f;

        private readonly StringBuilder _net = new StringBuilder(512);
        private string _netText;
        private float _nextNetRefresh;
        private float _smoothedDelta;
        private bool _visible = true;
        private GUIStyle _style;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            if (!Debug.isDebugBuild || GameInfo.IsDedicatedServer || Application.isBatchMode)
            {
                return;
            }

            var go = new GameObject(nameof(FrameStatsOverlay));
            DontDestroyOnLoad(go);
            go.AddComponent<FrameStatsOverlay>();
        }

        private void Update()
        {
            var dt = Time.unscaledDeltaTime;
            // Frame-rate independent exponential smoothing with time constant SmoothingSeconds.
            _smoothedDelta = _smoothedDelta <= 0f
                ? dt
                : Mathf.Lerp(_smoothedDelta, dt, 1f - Mathf.Exp(-dt / SmoothingSeconds));

            var keyboard = Keyboard.current;
            if (keyboard != null && keyboard.f3Key.wasPressedThisFrame)
            {
                _visible = !_visible;
            }

            if (_visible && Time.unscaledTime >= _nextNetRefresh)
            {
                _nextNetRefresh = Time.unscaledTime + NetRefreshSeconds;
                _netText = BuildNetText();
            }
        }

        private string BuildNetText()
        {
            var session = NetServices.Session;
            var stats = NetServices.Stats;
            if (session == null || stats == null ||
                (session.ClientState == NetConnectionState.Stopped && session.ServerState == NetConnectionState.Stopped &&
                 NetServices.Reconnect?.IsPending != true))
            {
                return null;
            }

            var c = CultureInfo.InvariantCulture;
            var tickRate = NetServices.Clock?.TickRate ?? NetworkTimings.ServerTickRate;
            var n = _net.Clear();
            n.Append("net ").Append(session.Role).Append(" | client ").Append(session.ClientState);
            if (session.ClientState == NetConnectionState.Stopped && session.LastDisconnectReason != DisconnectReason.None)
            {
                n.Append(" (").Append(session.LastDisconnectReason).Append(')');
            }

            n.Append(", server ").Append(session.ServerState).Append('\n');
            var reconnect = NetServices.Reconnect;
            if (reconnect != null && reconnect.IsPending)
            {
                n.AppendFormat(c, "reconnecting in {0:0.0} s (attempt {1})\n",
                    Mathf.Max(0f, reconnect.NextAttemptTime - Time.unscaledTime), reconnect.Attempt);
            }

            if (session.ClientState == NetConnectionState.Started)
            {
                var traffic = stats.ClientTraffic;
                var prediction = stats.Prediction;
                var loss = stats.PacketLossPercent < 0f ? "n/a (TCP)" : stats.PacketLossPercent.ToString("0.0", c) + " %";
                n.AppendFormat(c, "{0}  rtt {1} ms  loss {2}\n", stats.TransportName, stats.RoundTripMs, loss);
                n.AppendFormat(c, "rx {0:0.0} msg/s (tick {1} Hz)  {2:0.0} kB/s   tx {3:0.0} kB/s\n",
                    traffic.PacketsInPerSecond, tickRate, traffic.BytesInPerSecond / 1024f, traffic.BytesOutPerSecond / 1024f);
                n.AppendFormat(c, "pred err last {0:0.000} m  mean {1:0.000} m  corrections {2} (max {3:0.00} m)\n",
                    prediction.Last, prediction.Mean, prediction.Corrections, prediction.Max);
            }

            if (session.ServerState == NetConnectionState.Started)
            {
                var traffic = stats.ServerTraffic;
                n.AppendFormat(c, "server: {0} client(s)  in {1:0.0} kB/s  out {2:0.0} kB/s\n",
                    session.ConnectedClientCount, traffic.BytesInPerSecond / 1024f, traffic.BytesOutPerSecond / 1024f);
            }

            return n.ToString();
        }

        private void OnGUI()
        {
            if (!_visible || _smoothedDelta <= 0f)
            {
                return;
            }

            _style ??= new GUIStyle(GUI.skin.label) { fontSize = 14, normal = { textColor = Color.white } };
            GUI.Label(new Rect(10f, 10f, 320f, 24f),
                $"{1f / _smoothedDelta:0} fps  {_smoothedDelta * 1000f:0.0} ms  (F3)", _style);

            if (_netText != null)
            {
                // Top-right, clear of the connect panel (top-left) and the build label (bottom-right).
                GUI.Box(new Rect(Screen.width - NetWidth - 10f, 10f, NetWidth, 116f), GUIContent.none);
                GUI.Label(new Rect(Screen.width - NetWidth - 4f, 12f, NetWidth - 8f, 112f), _netText, _style);
            }
        }
    }
}
