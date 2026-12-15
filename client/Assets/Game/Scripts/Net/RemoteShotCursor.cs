namespace Game.Net
{
    /// <summary>
    /// Client: which received states of one remote player carried <see cref="PoseFlags.Fired"/> since the view time last
    /// passed them (ADR 005 W11, remote shot effects on the interpolation timeline). Each frame the view time advances;
    /// every fired state whose tick the view reached since the previous frame is reported once, in tick order, so the
    /// muzzle flash and tracer show at the pose that fired, when that pose is drawn. Library-free and allocation-free.
    /// <para>
    /// The first call only places the cursor at the view (states the client received before it drew the player are not
    /// replayed). A view that jumps far ahead (a stall, a resync) reports at most <see cref="MaxCatchUpTicks"/> ticks
    /// behind it. A state that arrives after the view passed its tick (only an unreliable transport reorders) is skipped.
    /// </para>
    /// </summary>
    public struct RemoteShotCursor
    {
        /// <summary>At most this many ticks behind the view are reported after a jump (half a second).</summary>
        public const uint MaxCatchUpTicks = 15;

        private uint _passed; // the newest tick already reported or skipped
        private bool _placed;
        private int _index; // where the scan of the current call goes on

        /// <summary>The cursor stands at a view (after the first <see cref="Begin"/>).</summary>
        public bool IsPlaced => _placed;

        /// <summary>Forget the position (a new player, a reconnect): the next <see cref="Begin"/> only places it.</summary>
        public void Reset()
        {
            _placed = false;
            _passed = 0;
            _index = 0;
        }

        /// <summary>
        /// Starts this frame's scan up to <paramref name="viewTick"/> (the whole tick the view reached). Call
        /// <see cref="Next"/> until it returns false.
        /// </summary>
        public void Begin(PoseBuffer buffer, uint viewTick)
        {
            _index = 0;
            _scanTo = viewTick;
            if (!_placed)
            {
                _placed = true;
                _passed = viewTick;
                _index = buffer != null ? buffer.Count : 0; // nothing to report on the first call
                return;
            }

            if (viewTick > _passed && viewTick - _passed > MaxCatchUpTicks)
            {
                _passed = viewTick - MaxCatchUpTicks;
            }
        }

        private uint _scanTo;

        /// <summary>
        /// The next fired state with a tick after the last reported one and at or before the scan's view tick, oldest
        /// first. False when there is none left; the cursor then stands at the view tick.
        /// </summary>
        public bool Next(PoseBuffer buffer, out PoseSample fired)
        {
            fired = default;
            if (buffer == null)
            {
                return false;
            }

            while (_index < buffer.Count)
            {
                var sample = buffer.Get(_index++);
                if (sample.Tick <= _passed)
                {
                    continue;
                }

                if (sample.Tick > _scanTo)
                {
                    break;
                }

                _passed = sample.Tick;
                if (sample.Fired)
                {
                    fired = sample;
                    return true;
                }
            }

            _index = buffer.Count;
            if (_scanTo > _passed)
            {
                _passed = _scanTo;
            }

            return false;
        }
    }
}
