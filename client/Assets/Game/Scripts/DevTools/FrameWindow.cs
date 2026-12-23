using System;
using System.Collections.Generic;
using System.Globalization;
using Game.Core;

namespace Game.DevTools
{
    /// <summary>What one frame cost and drew.</summary>
    public struct FrameSample
    {
        /// <summary>Main-thread work of the frame, without the wait for the display.</summary>
        public float BusyMs;

        /// <summary>From the start of the frame before to the start of this one.</summary>
        public float IntervalMs;
        public long DrawCalls, SetPasses, Triangles, GarbageBytes;
    }

    /// <summary>The numbers of a stretch of frames. The fields are the names in the log (JSON).</summary>
    [Serializable]
    public sealed class FrameSummary
    {
        public string name = string.Empty;
        public int frames;

        /// <summary>Main-thread work in milliseconds. The most a frame may take at 60 pictures per second is 16.7.</summary>
        public float busyMean, busyP50, busyP95, busyP99, busyMax;

        /// <summary>Pictures per second, as shown (never more than the display's).</summary>
        public float fps;

        /// <summary>Frames that took longer than 1.5 pictures of a 60 Hz display (25 ms).</summary>
        public int slowFrames;
        public float draws, setPasses, triangles, garbageKb;

        /// <summary>Everything the game holds, and the part of it in C#, in megabytes.</summary>
        public float memoryMb, managedMb;

        /// <summary><see cref="CrowdDrawStats"/>, per frame.</summary>
        public float bodies, drawn, fullMotion, frozen, cut, bakes, animatorSteps;
        public float[] perDetail = new float[4];

        /// <summary>One line for people.</summary>
        public override string ToString() => string.Format(CultureInfo.InvariantCulture,
            "busy {0:F2} ms (p95 {1:F2}, p99 {2:F2}, max {3:F1}), {4:F0} fps, {5} slow of {6}, draws {7:F0}, {8:F0}k triangles, {9:F0} MB, " +
            "zombies {10:F0} (seen {11:F0}, moving {12:F0}, frozen {13:F0}, cut {14:F0}), bakes {15:F1}, animators {16:F1}",
            busyMean, busyP95, busyP99, busyMax, fps, slowFrames, frames, draws, triangles / 1000f, memoryMb, bodies, drawn, fullMotion,
            frozen, cut, bakes, animatorSteps);
    }

    /// <summary>Collects frames and sums them up. Pure, apart from reading <see cref="CrowdDrawStats"/>.</summary>
    public sealed class FrameWindow
    {
        /// <summary>A frame that shows longer than this was seen as a hitch.</summary>
        public const float SlowMs = 25f;

        private readonly List<float> _busy = new List<float>(2048);
        private double _interval, _draws, _setPasses, _triangles, _garbage;
        private double _bodies, _drawn, _fullMotion, _frozen, _cut, _bakes, _animatorSteps;
        private readonly double[] _perDetail = new double[4];
        private int _slow;

        public int Frames => _busy.Count;

        public void Add(in FrameSample frame)
        {
            _busy.Add(frame.BusyMs);
            _interval += frame.IntervalMs;
            if (frame.IntervalMs > SlowMs) _slow++;
            _draws += frame.DrawCalls;
            _setPasses += frame.SetPasses;
            _triangles += frame.Triangles;
            _garbage += frame.GarbageBytes;
            _bodies += CrowdDrawStats.Bodies;
            _drawn += CrowdDrawStats.Drawn;
            _fullMotion += CrowdDrawStats.FullMotion;
            _frozen += CrowdDrawStats.Frozen;
            _cut += CrowdDrawStats.Cut;
            _bakes += CrowdDrawStats.Bakes;
            _animatorSteps += CrowdDrawStats.AnimatorSteps;
            for (var i = 0; i < _perDetail.Length; i++) _perDetail[i] += CrowdDrawStats.PerDetail[i];
        }

        /// <summary>Sums up and starts again.</summary>
        public FrameSummary Take(string name)
        {
            var result = new FrameSummary { name = name, frames = _busy.Count };
            var n = _busy.Count;
            if (n > 0)
            {
                var sum = 0d;
                foreach (var ms in _busy) sum += ms;
                _busy.Sort();
                result.busyMean = (float)(sum / n);
                result.busyP50 = At(0.5);
                result.busyP95 = At(0.95);
                result.busyP99 = At(0.99);
                result.busyMax = _busy[n - 1];
                result.fps = _interval > 0d ? (float)(1000d * n / _interval) : 0f;
                result.slowFrames = _slow;
                result.draws = (float)(_draws / n);
                result.setPasses = (float)(_setPasses / n);
                result.triangles = (float)(_triangles / n);
                result.garbageKb = (float)(_garbage / n / 1024d);
                result.bodies = (float)(_bodies / n);
                result.drawn = (float)(_drawn / n);
                result.fullMotion = (float)(_fullMotion / n);
                result.frozen = (float)(_frozen / n);
                result.cut = (float)(_cut / n);
                result.bakes = (float)(_bakes / n);
                result.animatorSteps = (float)(_animatorSteps / n);
                for (var i = 0; i < _perDetail.Length; i++) result.perDetail[i] = (float)(_perDetail[i] / n);
            }

            _busy.Clear();
            _interval = _draws = _setPasses = _triangles = _garbage = 0d;
            _bodies = _drawn = _fullMotion = _frozen = _cut = _bakes = _animatorSteps = 0d;
            Array.Clear(_perDetail, 0, _perDetail.Length);
            _slow = 0;
            return result;
        }

        /// <summary>The nearest-rank percentile of the sorted list.</summary>
        private float At(double share) => _busy[Math.Max(0, (int)Math.Ceiling(share * _busy.Count - 1e-6) - 1)];
    }
}
