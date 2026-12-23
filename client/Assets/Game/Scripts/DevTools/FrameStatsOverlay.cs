using System.Globalization;
using System.Text;
using Game.Core;
using Game.Net;
using Game.Player;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Game.DevTools
{
    /// <summary>
    /// Smoothed FPS, frame time and main-thread work (<see cref="FrameLog"/>) in the top-left corner, to keep an eye on the WebGL budgets while testing.
    /// Created automatically in editor play mode and Development builds (<see cref="Debug.isDebugBuild"/>);
    /// never in release builds or on the dedicated server. Toggle with F3.
    /// While a network session runs, a net block in the top-right corner shows (from <see cref="NetServices"/>):
    /// connection state, RTT, packet loss ("n/a (TCP)" on WebSocket), messages received per second (the snapshot
    /// rate) next to the tick rate, last/mean prediction error and reconcile corrections, and bytes in/out per second
    /// (transport payload). On a server or host it adds the server's totals.
    /// Below it, while the local player exists, a temporary stamina bar (ADR 003 step S7, until the real HUD): the
    /// predicted stamina with the sprint restart threshold marked, the regen delay, horizontal speed and the state's
    /// sprint and aim flags, and a weapon debug line (ADR 005: slot, phase and its ticks, fire credit, spray index and
    /// stage, and the owner's weapon prediction corrections per field; the player-facing weapon state is on the HUD,
    /// <c>Game.UI.GameHud</c>, since round 2). It reads
    /// the motor through <see cref="IPlayerMotorView"/>, so it stays netcode-free.
    /// </summary>
    public sealed class FrameStatsOverlay : MonoBehaviour
    {
        private const float SmoothingSeconds = 0.5f;
        private const float NetRefreshSeconds = 0.25f;
        private const float NetWidth = 420f;
        private const float NetHeight = 116f;
        private const float StaminaHeight = 86f;

        private readonly StringBuilder _net = new StringBuilder(512);
        private string _netText;
        private float _nextNetRefresh;
        private float _smoothedDelta;
        private bool _visible = true;
        private GUIStyle _style;
        private Transform _motorOwner; // the local player the cached view belongs to
        private IPlayerMotorView _motor;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            if (!Debug.isDebugBuild || GameInfo.IsDedicatedServer || Application.isBatchMode || Bench.Requested != null)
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
                $"{1f / _smoothedDelta:0} fps  {_smoothedDelta * 1000f:0.0} ms  busy {FrameLog.BusyMs:0.0} ms  (F3)", _style);

            if (_netText != null)
            {
                // Top-right, clear of the connect panel (top-left) and the build label (bottom-right).
                GUI.Box(new Rect(Screen.width - NetWidth - 10f, 10f, NetWidth, NetHeight), GUIContent.none);
                GUI.Label(new Rect(Screen.width - NetWidth - 4f, 12f, NetWidth - 8f, NetHeight - 4f), _netText, _style);
                DrawStamina(new Rect(Screen.width - NetWidth - 10f, 10f + NetHeight + 4f, NetWidth, StaminaHeight));
            }
        }

        /// <summary>
        /// The weapon debug line (ADR 005; what the player sees, slot, mode, magazine and reserve, is on the HUD since round
        /// 2): the reconciled timer fields (phase and its ticks, fire credit, spray index, recovery stage), then the
        /// owner's weapon prediction and inventory corrections.
        /// </summary>
        private static string WeaponText(in MotorState state)
        {
            var c = CultureInfo.InvariantCulture;
            var weapon = NetServices.Stats?.Prediction?.Weapon;
            var corrections = weapon != null
                ? string.Format(c, "\nweapon pred: {0}/{1} reconciles off ({2}); inventory {3}/{4}", weapon.Mismatched,
                    weapon.Compared, weapon.Describe(), weapon.InventoryCorrections, weapon.InventoryMessages)
                : string.Empty;
            if (!state.Armed)
            {
                return "unarmed" + corrections;
            }

            var w = state.Weapon;
            return string.Format(c, "slot {0} {1} t{2} credit {3} spray {4} stage {5}{6}", w.Slot, w.Phase, w.PhaseTicks,
                w.Credit, w.SprayIndex, w.Stage, corrections);
        }

        /// <summary>Temporary stamina bar of the local (predicted) player: client-only debug UI.</summary>
        private void DrawStamina(Rect area)
        {
            var local = NetServices.LocalPlayer;
            if (local != _motorOwner)
            {
                _motorOwner = local;
                _motor = local != null ? local.GetComponent<IPlayerMotorView>() : null;
            }

            if (_motor == null || local == null)
            {
                return;
            }

            var state = _motor.State;
            var settings = _motor.Settings;
            var max = Mathf.Max(1, PlayerMotorSimulation.StaminaCap(settings));
            var fill = Mathf.Clamp01(state.Stamina / (float)max);
            var restart = Mathf.Clamp01(settings.SprintRestartStamina / (float)max);
            var c = CultureInfo.InvariantCulture;
            var text = string.Format(c, "stamina {0,3:0}%{1}  {2:0.00} m/s{3}{4}{5}{6}", fill * 100f,
                state.RegenDelayTicks > 0 ? string.Format(c, " (regen in {0} t)", state.RegenDelayTicks) : string.Empty,
                state.HorizontalVelocity.magnitude, state.Sprinting ? "  SPRINT" : string.Empty,
                state.Aiming ? "  AIM" : string.Empty, state.Posture == Game.Net.Posture.Crouch ? "  CROUCH" : string.Empty,
                state.VaultTicksLeft > 0 ? "  VAULT" : string.Empty);

            GUI.Box(area, GUIContent.none);
            GUI.Label(new Rect(area.x + 6f, area.y + 2f, area.width - 12f, 22f), text, _style);
            GUI.Label(new Rect(area.x + 6f, area.y + 42f, area.width - 12f, 44f), WeaponText(state), _style);
            var bar = new Rect(area.x + 6f, area.y + 26f, area.width - 12f, 12f);
            var previous = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.6f);
            GUI.DrawTexture(bar, Texture2D.whiteTexture);
            GUI.color = fill >= restart || state.Sprinting ? new Color(0.3f, 0.85f, 0.4f) : new Color(0.95f, 0.55f, 0.2f);
            GUI.DrawTexture(new Rect(bar.x, bar.y, bar.width * fill, bar.height), Texture2D.whiteTexture);
            GUI.color = Color.white;
            GUI.DrawTexture(new Rect(bar.x + bar.width * restart - 1f, bar.y - 2f, 2f, bar.height + 4f), Texture2D.whiteTexture);
            GUI.color = previous;
        }
    }
}
