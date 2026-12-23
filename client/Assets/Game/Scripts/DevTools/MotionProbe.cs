using System.Collections.Generic;
using System.Globalization;
using Game.Core;
using Game.Net;
using Game.Player;
using UnityEngine;

namespace Game.DevTools
{
    /// <summary>
    /// Development builds only: measures how evenly the local player's drawn character (the smoothed "Graphics"
    /// child, which the camera follows) moves from frame to frame while the player moves, and logs one
    /// <c>[Motion]</c> line every 5 s: the drawn speed of each frame divided by the simulated speed (1 = even
    /// motion), its spread (cv), and the share of stall frames (under 0.25) and jump frames (over 1.75). Choppy
    /// motion at a steady frame rate shows up as a high spread with stalls next to jumps. Netcode-free: reads <see cref="NetServices.LocalPlayer"/> and <see cref="IPlayerMotorView"/>.
    /// </summary>
    [DefaultExecutionOrder(1000)]
    public sealed class MotionProbe : MonoBehaviour
    {
        private const float WindowSeconds = 5f;
        private const float MinSpeed = 1f;

        private readonly List<float> _speeds = new();
        private readonly List<float> _deltas = new();
        private Transform _player;
        private Transform _graphics;
        private IPlayerMotorView _motor;
        private Vector3 _lastGraphics;
        private bool _hasLast;
        private float _windowStart;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Create()
        {
            if (!Debug.isDebugBuild || GameInfo.IsDedicatedServer || Application.isBatchMode || Bench.Requested != null)
            {
                return;
            }

            // ?fps=N in the page URL (development builds only): cap the frame rate, to compare motion at frame rates
            // that are not a multiple of the 30 Hz tick (a 144 Hz monitor) on a 60 Hz test machine.
            var url = Application.absoluteURL ?? string.Empty;
            var at = url.IndexOf("fps=", System.StringComparison.Ordinal);
            if (at >= 0)
            {
                var end = at + 4;
                while (end < url.Length && char.IsDigit(url[end])) end++;
                if (int.TryParse(url.Substring(at + 4, end - at - 4), out var fps) && fps >= 10 && fps <= 1000)
                {
                    Application.targetFrameRate = fps;
                    Debug.Log($"[Motion] target frame rate {fps} (dev override)");
                }
            }

            var go = new GameObject(nameof(MotionProbe));
            DontDestroyOnLoad(go);
            go.AddComponent<MotionProbe>();
        }

        private void LateUpdate()
        {
            var local = NetServices.LocalPlayer;
            if (local != _player)
            {
                _player = local;
                _graphics = local != null ? local.Find("Graphics") : null;
                _motor = local != null ? local.GetComponent<IPlayerMotorView>() : null;
                _hasLast = false;
            }

            if (_graphics == null || _motor == null)
            {
                return;
            }

            var graphics = _graphics.position;
            var dt = Time.unscaledDeltaTime;
            var simulated = _motor.State.HorizontalVelocity.magnitude;
            if (_hasLast && simulated >= MinSpeed && dt > 0f)
            {
                // Drawn speed this frame relative to the simulated speed: 1 = perfectly even motion.
                var moved = new Vector2(graphics.x - _lastGraphics.x, graphics.z - _lastGraphics.z).magnitude;
                _speeds.Add(moved / dt / simulated);
                _deltas.Add(dt);
            }

            _lastGraphics = graphics;
            _hasLast = true;

            if (Time.unscaledTime - _windowStart >= WindowSeconds)
            {
                Report();
                _windowStart = Time.unscaledTime;
            }
        }

        private void Report()
        {
            if (_speeds.Count >= 30)
            {
                var mean = Mean(_speeds);
                var cv = StdDev(_speeds, mean);
                var dtMean = Mean(_deltas);
                var dtCv = StdDev(_deltas, dtMean) / Mathf.Max(dtMean, 1e-6f);
                int stalls = 0, jumps = 0;
                foreach (var s in _speeds)
                {
                    if (s < 0.25f) stalls++;
                    else if (s > 1.75f) jumps++;
                }

                Debug.Log(string.Format(CultureInfo.InvariantCulture,
                    "[Motion] frames {0} drawn/simulated speed mean {1:F3} cv {2:F3} stalls {3:F1}% jumps {4:F1}% | frame dt mean {5:F2} ms cv {6:F3}",
                    _speeds.Count, mean, cv, 100f * stalls / _speeds.Count, 100f * jumps / _speeds.Count,
                    dtMean * 1000f, dtCv));
            }

            _speeds.Clear();
            _deltas.Clear();
        }

        private static float Mean(List<float> values)
        {
            var sum = 0.0;
            foreach (var v in values) sum += v;
            return (float)(sum / values.Count);
        }

        private static float StdDev(List<float> values, float mean)
        {
            var sum = 0.0;
            foreach (var v in values) sum += (v - mean) * (v - mean);
            return Mathf.Sqrt((float)(sum / values.Count));
        }
    }
}
