using System.Collections.Generic;
using System.Diagnostics;
using Game.Core;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.Profiling;
using Debug = UnityEngine.Debug;

namespace Game.DevTools
{
    /// <summary>
    /// Measures how long the main thread works on every frame, which the pictures per second cannot show: a browser never
    /// draws more often than the display. Writes a <c>[Frame]</c> line to the console every 10 s. Only where
    /// <see cref="Allowed"/>: Development builds and the benchmark's builds (ADR 027), never in a release.
    /// </summary>
    public sealed class FrameLog : MonoBehaviour
    {
        private const float WindowSeconds = 10f;

        private struct FrameBegins { }
        private struct FrameEnds { }

        private static readonly FrameWindow Window = new FrameWindow();
        private static ProfilerRecorder _draws, _setPasses, _triangles, _garbage;
        private static long _begun, _previous;

        /// <summary>The work of the last frame, smoothed, for the overlay.</summary>
        public static float BusyMs { get; private set; }

        /// <summary>Whether this build has the measuring tools.</summary>
        public static bool Allowed =>
#if GAME_BENCH
            !GameInfo.IsDedicatedServer && !Application.isBatchMode;
#else
            Debug.isDebugBuild && !GameInfo.IsDedicatedServer && !Application.isBatchMode;
#endif

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            if (!Allowed)
            {
                return;
            }

            // The first and the last thing of a frame: everything the game and the engine do lies between.
            var loop = PlayerLoop.GetCurrentPlayerLoop();
            var systems = new List<PlayerLoopSystem>(loop.subSystemList);
            systems.RemoveAll(s => s.type == typeof(FrameBegins) || s.type == typeof(FrameEnds));
            systems.Insert(0, new PlayerLoopSystem { type = typeof(FrameBegins), updateDelegate = Begin });
            systems.Add(new PlayerLoopSystem { type = typeof(FrameEnds), updateDelegate = End });
            loop.subSystemList = systems.ToArray();
            PlayerLoop.SetPlayerLoop(loop);

            _begun = _previous = 0;
            var go = new GameObject(nameof(FrameLog));
            DontDestroyOnLoad(go);
            go.AddComponent<FrameLog>();
        }

        private void OnEnable()
        {
            _draws = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count");
            _setPasses = ProfilerRecorder.StartNew(ProfilerCategory.Render, "SetPass Calls Count");
            _triangles = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Triangles Count");
            _garbage = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");
            if (Bench.Requested == null) InvokeRepeating(nameof(Write), WindowSeconds, WindowSeconds);
        }

        private void OnDisable()
        {
            _draws.Dispose();
            _setPasses.Dispose();
            _triangles.Dispose();
            _garbage.Dispose();
        }

        private void Write() => Debug.Log($"[Frame] {Take("play")}");

        /// <summary>The frames since the last call.</summary>
        public static FrameSummary Take(string name)
        {
            var result = Window.Take(name);
            result.memoryMb = Profiler.GetTotalReservedMemoryLong() / 1048576f;
            result.managedMb = Profiler.GetMonoUsedSizeLong() / 1048576f;
            return result;
        }

        private static void Begin()
        {
            _previous = _begun;
            _begun = Stopwatch.GetTimestamp();
        }

        private static void End()
        {
            if (_begun == 0 || _previous == 0)
            {
                return;
            }

            var toMs = 1000d / Stopwatch.Frequency;
            var busy = (float)((Stopwatch.GetTimestamp() - _begun) * toMs);
            BusyMs = Mathf.Lerp(BusyMs, busy, 0.05f);
            Window.Add(new FrameSample
            {
                BusyMs = busy,
                IntervalMs = (float)((_begun - _previous) * toMs),
                DrawCalls = Last(_draws),
                SetPasses = Last(_setPasses),
                Triangles = Last(_triangles),
                GarbageBytes = Last(_garbage),
            });
        }

        private static long Last(ProfilerRecorder counter) => counter.Valid ? counter.LastValue : 0;
    }
}
