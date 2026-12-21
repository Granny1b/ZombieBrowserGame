using System;
using System.Collections.Generic;
using System.Text;
using Game.Net;
using Game.Net.Combat;
using UnityEngine;

namespace Game.Windows.Server
{
    /// <summary>
    /// The server's windows (ADR 024 W5, W11). Casts every attack's air against the panes (<see cref="GameLayers.GlassMask"/>):
    /// a whole pane it crosses breaks, its collider goes off and zombies hear it. A broken window is whole again after
    /// <see cref="WindowRules.RepairSeconds"/>, but only while no player is within <see cref="WindowRules.KeepAwayM"/>; one
    /// window is looked at per tick. State lives in memory only: a restart makes every pane whole. Main thread; no allocation
    /// per pass or tick.
    /// </summary>
    public sealed class WindowService : IWindowServer
    {
        private const int MaxCastHits = 16;
        private static readonly string[] KindNames = { "bullet", "pellets", "projectile", "melee" };

        private readonly BreakableWindow[] _windows;
        private readonly WindowVariant[] _variants;
        private readonly Dictionary<Collider, int> _byPane = new Dictionary<Collider, int>();
        private readonly double[] _brokenAt;
        private readonly RaycastHit[] _hits = new RaycastHit[MaxCastHits];
        private readonly WindowLaunchOptions _options;
        private readonly float _repairSeconds;
        private readonly float _keepAwaySq;
        private readonly bool _repairNear;
        private readonly Func<double> _now;
        private readonly Action<int, Vector3, float> _noise;
        private readonly int[] _breaksByKind = new int[KindNames.Length + 1];

        private ulong _broken;
        private int _cursor;
        private int _repairs;
        private long _passes;
        private long _glassHits;

        public WindowService(BreakableWindow[] windows, WindowCatalog catalog, WindowLaunchOptions options, Func<double> now,
            Action<int, Vector3, float> noise)
        {
            _windows = windows ?? Array.Empty<BreakableWindow>();
            if (_windows.Length > WindowSet.MaxWindows)
            {
                throw new ArgumentException($"{_windows.Length} windows; at most {WindowSet.MaxWindows}.");
            }

            _variants = new WindowVariant[_windows.Length];
            _brokenAt = new double[_windows.Length];
            for (var i = 0; i < _windows.Length; i++)
            {
                var window = _windows[i];
                _variants[i] = catalog != null ? catalog.Find(window.Variant) : null;
                if (_variants[i] == null)
                {
                    throw new ArgumentException($"Window {window.Id}: no kind {window.Variant} in the window catalog.");
                }

                window.Pane.enabled = true;
                _byPane[window.Pane] = i;
            }

            var rules = catalog != null ? catalog.Rules : new WindowRules();
            _options = options;
            _repairNear = options.RepairSeconds > 0f;
            _repairSeconds = _repairNear ? options.RepairSeconds : rules.RepairSeconds;
            _keepAwaySq = rules.KeepAwayM * rules.KeepAwayM;
            _now = now ?? (() => Time.realtimeSinceStartupAsDouble);
            _noise = noise;
        }

        public int Count => _windows.Length;

        public ulong Broken => _broken;

        public int Version { get; private set; }

        public float RepairSeconds => _repairSeconds;

        public void OnPass(in ShotPass pass)
        {
            _passes++;
            if (_options.Off || _broken == WindowCodec.Mask(_windows.Length) || !(pass.Distance > 0f))
            {
                return;
            }

            int count;
            if (pass.Radius > 0f)
            {
                // The NonAlloc sweep also reports a pane the sphere starts in (distance 0), unlike Physics.SphereCast.
                count = Physics.SphereCastNonAlloc(pass.Origin, pass.Radius, pass.Direction, _hits, pass.Distance, GameLayers.GlassMask,
                    QueryTriggerInteraction.Ignore);
            }
            else
            {
                count = Physics.RaycastNonAlloc(pass.Origin, pass.Direction, _hits, pass.Distance, GameLayers.GlassMask,
                    QueryTriggerInteraction.Ignore);
            }

            for (var i = 0; i < count; i++)
            {
                TryBreak(_hits[i].collider, pass);
            }
        }

        /// <summary>Breaks a whole window; false when it is broken already or off. Idempotent.</summary>
        public bool Break(int index, in ShotPass by)
        {
            var bit = 1UL << index;
            if (_options.Off || (uint)index >= (uint)_windows.Length || (_broken & bit) != 0)
            {
                return false;
            }

            _broken |= bit;
            _brokenAt[index] = _now();
            _windows[index].Pane.enabled = false;
            Version++;
            var kind = (int)by.Kind;
            _breaksByKind[kind < KindNames.Length ? kind : KindNames.Length]++;
            var variant = _variants[index];
            if (variant.NoiseRadiusM > 0f)
            {
                _noise?.Invoke(by.ShooterId, _windows[index].Foot(variant), variant.NoiseRadiusM);
            }

            return true;
        }

        public void Tick(uint tick, IReadOnlyList<Vector3> players)
        {
            if (_broken == 0 || _windows.Length == 0)
            {
                return;
            }

            _cursor = (_cursor + 1) % _windows.Length;
            var i = _cursor;
            var bit = 1UL << i;
            if ((_broken & bit) == 0 || _now() - _brokenAt[i] < _repairSeconds)
            {
                return;
            }

            if (!_repairNear && players != null)
            {
                var foot = _windows[i].Foot(_variants[i]);
                for (var p = 0; p < players.Count; p++)
                {
                    if ((players[p] - foot).sqrMagnitude < _keepAwaySq)
                    {
                        return; // somebody is near: not while they watch
                    }
                }
            }

            Repair(i);
        }

        public void End()
        {
            for (var i = 0; i < _windows.Length; i++)
            {
                if (_windows[i] != null && _windows[i].Pane != null)
                {
                    _windows[i].Pane.enabled = true;
                }
            }

            _broken = 0;
            Version++;
        }

        public void AppendJson(StringBuilder j)
        {
            j.Append("{\"count\":").Append(_windows.Length)
                .Append(",\"broken\":").Append(CountBits(_broken))
                .Append(",\"breaks\":{");
            for (var k = 0; k < KindNames.Length; k++)
            {
                j.Append(k > 0 ? "," : string.Empty).Append('"').Append(KindNames[k]).Append("\":").Append(_breaksByKind[k]);
            }

            j.Append("},\"repairs\":").Append(_repairs)
                .Append(",\"passes\":").Append(_passes)
                .Append(",\"glassHits\":").Append(_glassHits)
                .Append(",\"off\":").Append(_options.Off ? "true" : "false")
                .Append('}');
        }

        private void TryBreak(Collider collider, in ShotPass pass)
        {
            if (collider != null && _byPane.TryGetValue(collider, out var index))
            {
                _glassHits++;
                Break(index, pass);
            }
        }

        private void Repair(int i)
        {
            _broken &= ~(1UL << i);
            _windows[i].Pane.enabled = true;
            _repairs++;
            Version++;
        }

        private static int CountBits(ulong v)
        {
            var n = 0;
            for (; v != 0; v &= v - 1)
            {
                n++;
            }

            return n;
        }
    }
}
