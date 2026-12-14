using System.Collections.Generic;

namespace Game.Net.Server
{
    /// <summary>
    /// Server, one player: its recent simulated inputs (<see cref="ShooterSnapshot"/> by input tick, newest
    /// <see cref="Capacity"/>) and its fire requests that wait for their input tick to be simulated (at most
    /// <see cref="ShotRules.MaxPendingShots"/>, so a client cannot grow it). Pure bookkeeping; the decisions are in
    /// <see cref="HitValidationService"/>.
    /// </summary>
    public sealed class ShooterInputs
    {
        /// <summary>Recorded inputs kept: more than <see cref="ShotRules.MaxInputWindowTicks"/>, so the window always fits.</summary>
        public const int Capacity = 64;

        private readonly ShooterSnapshot[] _ring = new ShooterSnapshot[Capacity];
        private int _count;
        private int _newest = -1;

        /// <summary>Waiting requests, in arrival order (input ticks increasing: older or equal ones are rejected as duplicates).</summary>
        public readonly List<FireSubmission> Waiting = new List<FireSubmission>(8);

        public bool HasInputs => _count > 0;

        /// <summary>The newest simulated input tick (valid when <see cref="HasInputs"/>).</summary>
        public uint NewestInputTick => _count > 0 ? _ring[_newest].InputTick : 0u;

        /// <summary>The input tick of the newest accepted (validated or buffered) shot; shots must name a later one.</summary>
        public uint LastShotInputTick;

        public bool HasShot;

        public void Record(in ShooterSnapshot snapshot)
        {
            if (_count > 0 && snapshot.InputTick <= _ring[_newest].InputTick)
            {
                // FishNet runs a client's inputs in tick order; anything else is a restarted clock: start over.
                if (snapshot.InputTick == _ring[_newest].InputTick)
                {
                    _ring[_newest] = snapshot;
                    return;
                }

                _count = 0;
                _newest = -1;
                HasShot = false;
            }

            _newest = (_newest + 1) % Capacity;
            _ring[_newest] = snapshot;
            if (_count < Capacity)
            {
                _count++;
            }
        }

        /// <summary>The recorded state after input tick <paramref name="inputTick"/>, if it was simulated and is still kept.</summary>
        public bool TryGet(uint inputTick, out ShooterSnapshot snapshot)
        {
            for (var i = 0; i < _count; i++)
            {
                var entry = _ring[(_newest - i + Capacity) % Capacity];
                if (entry.InputTick == inputTick)
                {
                    snapshot = entry;
                    return true;
                }

                if (entry.InputTick < inputTick)
                {
                    break; // newest first, increasing ticks: it is not there
                }
            }

            snapshot = default;
            return false;
        }

        public void Clear()
        {
            _count = 0;
            _newest = -1;
            Waiting.Clear();
            HasShot = false;
            LastShotInputTick = 0;
        }
    }
}
