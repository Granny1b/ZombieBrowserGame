using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Net
{
    /// <summary>
    /// A point in server time between two ticks: the poses of <see cref="Tick"/> and <see cref="Tick"/> + 1 blended by
    /// <see cref="Alpha"/> (0 = exactly <see cref="Tick"/>). This is what a client draws remote players at, and what
    /// it reports with a shot so the server can rewind to exactly the same pose (ADR 001 M6).
    /// </summary>
    public readonly struct ViewTime : IEquatable<ViewTime>
    {
        public readonly uint Tick;

        /// <summary>0 (inclusive) to 1 (exclusive).</summary>
        public readonly float Alpha;

        public ViewTime(uint tick, float alpha)
        {
            Tick = tick;
            Alpha = alpha;
        }

        /// <summary>Ticks as one number (for ages and logs; never for interpolation, which uses Tick and Alpha).</summary>
        public double Value => Tick + (double)Alpha;

        /// <summary>Splits a tick count into tick and fraction. Negative values give tick 0.</summary>
        public static ViewTime FromTicks(double ticks)
        {
            if (!(ticks > 0d)) // also NaN
            {
                return default;
            }

            var tick = Math.Floor(ticks);
            var alpha = (float)(ticks - tick);
            if (alpha >= 1f) // float rounding just below the next tick
            {
                return new ViewTime((uint)tick + 1u, 0f);
            }

            return new ViewTime((uint)tick, alpha);
        }

        /// <summary>Alpha is a number in [0, 1).</summary>
        public bool IsValid => Alpha >= 0f && Alpha < 1f; // false for NaN

        public bool Equals(ViewTime other) => Tick == other.Tick && Alpha.Equals(other.Alpha);
        public override bool Equals(object obj) => obj is ViewTime other && Equals(other);
        public override int GetHashCode() => (int)Tick ^ Alpha.GetHashCode();
        public override string ToString() => Value.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The one interpolation of player poses between two ticks (ADR 003, "Interpolation rule for every field"). The client
    /// draws remote players with it and the server rewinds hitboxes with it, so both compute the same values from the
    /// same states and the same alpha, for every field.
    /// </summary>
    public static class PoseInterpolation
    {
        /// <summary>
        /// Two states of one body farther apart than this are a teleport (ADR 017): a fall at full speed is 1.3 m per tick, and
        /// zombies, whose states are up to 6 ticks apart, move less than 1 m.
        /// </summary>
        public const float JumpMetres = 8f;

        public static bool IsJump(Vector3 from, Vector3 to) => (to - from).sqrMagnitude > JumpMetres * JumpMetres;

        /// <summary>Blended, except across a teleport: there is nobody on the line between the two places.</summary>
        public static Vector3 Feet(Vector3 from, Vector3 to, float alpha) =>
            IsJump(from, to) ? Discrete(from, to, alpha) : Vector3.LerpUnclamped(from, to, alpha);

        /// <summary>Shortest way around, degrees.</summary>
        public static float Yaw(float from, float to, float alpha) => Mathf.LerpAngle(from, to, alpha);

        /// <summary>Plain lerp of the dequantized pitch, degrees.</summary>
        public static float Pitch(float from, float to, float alpha) => Mathf.LerpUnclamped(from, to, alpha);

        /// <summary>
        /// The rule for every discrete field (posture, flags): the earlier state's value before half-way, the later
        /// one's from half-way on. One function for client and server, so both switch at the same alpha.
        /// </summary>
        public static T Discrete<T>(T from, T to, float alpha) => alpha < 0.5f ? from : to;

        /// <summary>Every field of two received states blended at <paramref name="alpha"/> (tick = the earlier one's).</summary>
        public static PoseSample Sample(in PoseSample from, in PoseSample to, float alpha) => new PoseSample
        {
            Tick = from.Tick,
            Feet = Feet(from.Feet, to.Feet, alpha),
            Yaw = Yaw(from.Yaw, to.Yaw, alpha),
            Pitch = Pitch(from.Pitch, to.Pitch, alpha),
            Flags = Discrete(from.Flags, to.Flags, alpha),
        };
    }

    /// <summary>
    /// Discrete per-player state in the remote-state broadcast (ADR 003, "Remote-state broadcast"): bits 0-1 the
    /// <see cref="Net.Posture"/> (Prone reserved), then aiming, airborne, vaulting (step S12), sprinting, and (ADR 005
    /// W11, round 2) bit 6 fired (the weapon step of this tick fired a shot or started a melee swing) and bit 7
    /// reloading. Every bit is defined since then. No shoulder bit (D5). Use <see cref="PoseFlagBits"/> to pack and
    /// read it.
    /// </summary>
    [Flags]
    public enum PoseFlags : byte
    {
        None = 0,

        /// <summary>The two posture bits (<see cref="PoseFlagBits.GetPosture"/>).</summary>
        PostureMask = 3,

        Aiming = 4,
        Airborne = 8,

        /// <summary>A vault is running (<see cref="MotorState.VaultTicksLeft"/> above 0, step S12).</summary>
        Vaulting = 16,

        Sprinting = 32,

        /// <summary>
        /// The server's weapon step of this tick fired a shot or started a melee swing (ADR 005 W11: one bit is enough,
        /// at most one shot per tick). Observers draw the muzzle flash and tracer when their view reaches this tick.
        /// </summary>
        Fired = 64,

        /// <summary>A reload runs after this tick (<see cref="Combat.WeaponPhase.Reloading"/>; ADR 005 W11).</summary>
        Reloading = 128,

        /// <summary>Every defined bit (all eight since ADR 005 round 2).</summary>
        Known = PostureMask | Aiming | Airborne | Vaulting | Sprinting | Fired | Reloading,
    }

    /// <summary>Packs and reads <see cref="PoseFlags"/>.</summary>
    public static class PoseFlagBits
    {
        public static PoseFlags Pack(Posture posture, bool aiming, bool airborne, bool vaulting, bool sprinting,
            bool fired = false, bool reloading = false)
        {
            var flags = (PoseFlags)((byte)posture <= (byte)Posture.Prone ? (byte)posture : (byte)Posture.Stand);
            if (aiming) flags |= PoseFlags.Aiming;
            if (airborne) flags |= PoseFlags.Airborne;
            if (vaulting) flags |= PoseFlags.Vaulting;
            if (sprinting) flags |= PoseFlags.Sprinting;
            if (fired) flags |= PoseFlags.Fired;
            if (reloading) flags |= PoseFlags.Reloading;
            return flags;
        }

        /// <summary>The posture in the two posture bits; the unused value 3 reads as Stand.</summary>
        public static Posture GetPosture(PoseFlags flags)
        {
            var value = (byte)(flags & PoseFlags.PostureMask);
            return value <= (byte)Posture.Prone ? (Posture)value : Posture.Stand;
        }

        public static bool Has(PoseFlags flags, PoseFlags flag) => (flags & flag) != 0;
    }

    /// <summary>One authoritative state of a remote player as the server sent it: where it stood after a tick.</summary>
    public struct PoseSample
    {
        public uint Tick;
        public Vector3 Feet;
        public float Yaw;

        /// <summary>Degrees (positive down), dequantized from the broadcast (<see cref="PoseQuantization.UnpackPitch"/>).</summary>
        public float Pitch;

        /// <summary>Posture, aiming, airborne, vaulting and sprinting (<see cref="PoseFlagBits"/>).</summary>
        public PoseFlags Flags;

        public Posture Posture => PoseFlagBits.GetPosture(Flags);
        public bool Aiming => PoseFlagBits.Has(Flags, PoseFlags.Aiming);
        public bool Airborne => PoseFlagBits.Has(Flags, PoseFlags.Airborne);
        public bool Sprinting => PoseFlagBits.Has(Flags, PoseFlags.Sprinting);
        public bool Vaulting => PoseFlagBits.Has(Flags, PoseFlags.Vaulting);

        /// <summary>The weapon fired (or a melee swing started) in this tick (ADR 005 W11).</summary>
        public bool Fired => PoseFlagBits.Has(Flags, PoseFlags.Fired);

        /// <summary>A reload runs after this tick (ADR 005 W11).</summary>
        public bool Reloading => PoseFlagBits.Has(Flags, PoseFlags.Reloading);
    }

    /// <summary>
    /// The received server states of one remote player, ordered by tick, and the pose at a <see cref="ViewTime"/>.
    /// Interpolates only: a view time before the oldest or after the newest state holds that state (no extrapolation).
    /// </summary>
    public sealed class PoseBuffer
    {
        /// <summary>One second at 30 Hz: far more than the interpolation delay needs.</summary>
        public const int DefaultCapacity = 32;

        private readonly PoseSample[] _samples;
        private int _start; // index of the oldest sample
        private int _count;

        public PoseBuffer(int capacity = DefaultCapacity)
        {
            if (capacity < 2)
            {
                throw new ArgumentOutOfRangeException(nameof(capacity));
            }

            _samples = new PoseSample[capacity];
        }

        public int Count => _count;

        /// <summary>The <paramref name="index"/>-th stored state, oldest first (0 .. <see cref="Count"/> - 1).</summary>
        public PoseSample Get(int index)
        {
            if ((uint)index >= (uint)_count)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }

            return At(index);
        }

        public uint NewestTick => _count > 0 ? At(_count - 1).Tick : 0u;
        public uint OldestTick => _count > 0 ? At(0).Tick : 0u;

        private ref PoseSample At(int i) => ref _samples[(_start + i) % _samples.Length];

        public void Clear()
        {
            _start = 0;
            _count = 0;
        }

        /// <summary>
        /// Stores the state of <paramref name="tick"/>. A duplicate tick is ignored; an older tick (reordered
        /// datagram) is inserted in order; when full, the oldest state is dropped. Returns false when the state was
        /// not stored (duplicate, or older than everything in a full buffer).
        /// </summary>
        public bool Add(uint tick, Vector3 feet, float yaw) => Add(new PoseSample { Tick = tick, Feet = feet, Yaw = yaw });

        /// <summary>
        /// Stores <paramref name="sample"/> (all fields as received). A duplicate tick is ignored; an older tick
        /// (reordered datagram) is inserted in order; when full, the oldest state is dropped. Returns false when the state
        /// was not stored (duplicate, or older than everything in a full buffer).
        /// </summary>
        public bool Add(in PoseSample sample)
        {
            var tick = sample.Tick;
            if (_count == 0 || tick > At(_count - 1).Tick)
            {
                if (_count == _samples.Length)
                {
                    _start = (_start + 1) % _samples.Length;
                    _count--;
                }

                At(_count) = sample;
                _count++;
                return true;
            }

            // Older than the newest: find its place (rare: only unreliable transports reorder).
            var index = _count - 1;
            while (index >= 0 && At(index).Tick > tick)
            {
                index--;
            }

            if (index >= 0 && At(index).Tick == tick)
            {
                return false; // duplicate
            }

            if (index < 0 && _count == _samples.Length)
            {
                return false; // older than everything in a full buffer
            }

            if (_count == _samples.Length)
            {
                // Drop the oldest to make room; the insertion point moves down by one.
                _start = (_start + 1) % _samples.Length;
                _count--;
                index--;
            }

            for (var i = _count; i > index + 1; i--)
            {
                At(i) = At(i - 1);
            }

            At(index + 1) = sample;
            _count++;
            return true;
        }

        /// <summary>The feet and yaw at <paramref name="view"/>; see <see cref="TrySample(ViewTime,out PoseSample,out bool)"/>.</summary>
        public bool TrySample(ViewTime view, out Vector3 feet, out float yaw, out bool exact)
        {
            var found = TrySample(view, out PoseSample pose, out exact);
            feet = pose.Feet;
            yaw = pose.Yaw;
            return found;
        }

        /// <summary>
        /// The pose at <paramref name="view"/>, every field blended by <see cref="PoseInterpolation.Sample"/>. Returns
        /// false when the buffer is empty. <paramref name="exact"/> is true when the states of <c>view.Tick</c> and (for
        /// a non-zero alpha) <c>view.Tick + 1</c> were both present, so the result equals the server's
        /// <c>HitboxHistory</c> rewind to the same view time.
        /// </summary>
        public bool TrySample(ViewTime view, out PoseSample pose, out bool exact)
        {
            pose = default;
            exact = false;
            if (_count == 0)
            {
                return false;
            }

            // Newest sample at or before view.Tick.
            var a = _count - 1;
            while (a >= 0 && At(a).Tick > view.Tick)
            {
                a--;
            }

            if (a < 0)
            {
                pose = At(0); // view before the first state: hold it
                return true;
            }

            var from = At(a);
            if (from.Tick == view.Tick && view.Alpha <= 0f)
            {
                pose = from; // exactly on a received tick
                exact = true;
                return true;
            }

            if (a == _count - 1)
            {
                pose = from; // past the newest state: hold it (no extrapolation)
                return true;
            }

            var to = At(a + 1);
            float t;
            if (from.Tick == view.Tick && to.Tick == view.Tick + 1u)
            {
                t = view.Alpha; // the normal case: same alpha as the server, bit for bit
                exact = true;
            }
            else
            {
                t = (float)((view.Value - from.Tick) / (to.Tick - (double)from.Tick)); // a state is missing: bridge it
            }

            pose = PoseInterpolation.Sample(from, to, t);
            return true;
        }
    }

    /// <summary>
    /// The client's clock for drawing remote players: a <see cref="ViewTime"/> that advances smoothly with local time
    /// and stays <see cref="DelayTicks"/> behind the newest server state received. The arrival time of new ticks is
    /// averaged (one sample per frame: the newest tick that arrived in it), so network and frame jitter does not shake
    /// the view. The view never runs past the newest received tick (no extrapolation) and never goes backwards; when
    /// the stream is more than <see cref="ResyncTicks"/> off the average (stall, hitch) the average restarts.
    /// Library-free; the netcode adapter feeds it the tick of every received state and advances it once per frame.
    /// </summary>
    public sealed class RemoteViewClock
    {
        /// <summary>Weight of each frame's newest tick in the arrival-time average (about 1 s at 30 Hz).</summary>
        public const double Smoothing = 0.05d;

        /// <summary>A tick that arrives this many ticks off the average restarts the average.</summary>
        public const double ResyncTicks = 6d;

        private readonly double _tickRate;
        private double _offset; // server ticks minus local seconds * tick rate, averaged
        private double _view; // ticks
        private uint _newest;
        private bool _started;
        private bool _pending; // a new tick arrived since the last Advance
        private double _pendingTime;
        private int _lastFrame = -1;

        public RemoteViewClock(int tickRate, double delayTicks)
        {
            if (tickRate <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(tickRate));
            }

            _tickRate = tickRate;
            DelayTicks = delayTicks;
        }

        /// <summary>How far behind the newest received tick the view is held (on average), ticks.</summary>
        public double DelayTicks { get; }

        /// <summary>True once a server state was received.</summary>
        public bool IsRunning => _started;

        public uint NewestTick => _newest;

        /// <summary>The view time of the last <see cref="Advance"/>: what remote players are drawn at.</summary>
        public ViewTime Current { get; private set; }

        /// <summary>How often the arrival average restarted (stalls, hitches).</summary>
        public int Resyncs { get; private set; }

        public void Reset()
        {
            _started = false;
            _pending = false;
            _newest = 0u;
            _view = 0d;
            _offset = 0d;
            _lastFrame = -1;
            Current = default;
            Resyncs = 0;
        }

        /// <summary>A server state of <paramref name="tick"/> arrived at local time <paramref name="now"/> (seconds).</summary>
        public void OnStateReceived(uint tick, double now)
        {
            if (!_started)
            {
                _started = true;
                _newest = tick;
                _offset = tick - now * _tickRate;
                _view = Math.Max(0d, tick - DelayTicks);
                Current = ViewTime.FromTicks(_view);
                return;
            }

            if (tick <= _newest)
            {
                return; // only the first arrival of a tick says how late the stream is
            }

            _newest = tick;
            _pending = true;
            _pendingTime = now;
        }

        /// <summary>
        /// Moves the view to local time <paramref name="now"/> (seconds) and returns it. Call once per frame, after
        /// the frame's network messages were read; repeated calls with the same <paramref name="frame"/> return the
        /// same view.
        /// </summary>
        public ViewTime Advance(double now, int frame)
        {
            if (!_started || frame == _lastFrame)
            {
                return Current;
            }

            _lastFrame = frame;
            if (_pending)
            {
                _pending = false;
                var sample = _newest - _pendingTime * _tickRate;
                if (Math.Abs(sample - _offset) > ResyncTicks)
                {
                    _offset = sample;
                    Resyncs++;
                }
                else
                {
                    _offset += (sample - _offset) * Smoothing;
                }
            }

            var target = now * _tickRate + _offset - DelayTicks;
            if (target > _view)
            {
                _view = target; // never backwards: a late stream holds the view until it catches up
            }

            if (_view > _newest)
            {
                _view = _newest; // never past what we have
            }

            Current = ViewTime.FromTicks(_view);
            return Current;
        }
    }

    /// <summary>
    /// Server: which ticks of one player's state were sent to which client connection, as runs of consecutive ticks
    /// (the current one and the one before), and from which tick of each run the client confirmed it had the player
    /// (<see cref="OnAcknowledged"/>). Lag compensation lets a shot hit the player only at a view time whose states the
    /// shooter's client was sent and could draw, so it could have shown the player there. That is decided by what was
    /// sent at the view time, not by the interest set when the shot arrives: a player who walked into range after the
    /// view time cannot be hit unseen, and one who walked out of range after it can still be hit where the client saw it.
    /// Sent is not enough on its own: a client skips the states of a player it has not spawned yet (the reliable spawn
    /// can arrive after the first unreliable states, e.g. resent after a loss on UDP) and hides the player until its view
    /// reaches the first state it kept; it acknowledges that tick, and earlier ticks of the run never count.
    /// It also reports when it despawns the player (<see cref="OnStoppedDrawing"/>): it keeps drawing a few ticks behind
    /// the newest state, so the last states it was sent were never drawn, and from then on it draws the player nowhere.
    /// </summary>
    public sealed class SentStateLog
    {
        private struct Run
        {
            public uint First;
            public uint Last;

            /// <summary>The earliest tick of this run the client acknowledged; valid when <see cref="Acknowledged"/>.</summary>
            public uint DrawnFrom;
            public bool Acknowledged;

            public bool Contains(uint tick) => tick >= First && tick <= Last;

            public bool Covers(uint first, uint last) =>
                Acknowledged && first >= First && first >= DrawnFrom && last <= Last;

            public void Acknowledge(uint tick)
            {
                DrawnFrom = Acknowledged ? Math.Min(DrawnFrom, tick) : tick;
                Acknowledged = true;
            }
        }

        private struct Entry
        {
            public Run Current;
            public Run Previous;
            public bool HasPrevious;
        }

        private readonly Dictionary<int, Entry> _entries = new Dictionary<int, Entry>();
        private readonly List<int> _stale = new List<int>();

        /// <summary>Connections with a recorded run.</summary>
        public int ConnectionCount => _entries.Count;

        /// <summary>The state of <paramref name="tick"/> was sent to <paramref name="connectionId"/>.</summary>
        public void OnSent(int connectionId, uint tick)
        {
            if (!_entries.TryGetValue(connectionId, out var entry))
            {
                _entries[connectionId] = new Entry { Current = new Run { First = tick, Last = tick } };
                return;
            }

            if (tick == entry.Current.Last)
            {
                return;
            }

            if (tick == entry.Current.Last + 1u)
            {
                entry.Current.Last = tick;
            }
            else
            {
                // A gap (the player was out of the client's interest) or a restarted tick clock: a new run.
                entry.Previous = entry.Current;
                entry.HasPrevious = true;
                entry.Current = new Run { First = tick, Last = tick };
            }

            _entries[connectionId] = entry;
        }

        /// <summary>
        /// <paramref name="connectionId"/> reports that it keeps the player's states from <paramref name="tick"/> on
        /// (the first state it stored after spawning the player, or an earlier one that arrived late). The run that
        /// contains the tick counts from there; a tick that was never sent (or was forgotten) is ignored.
        /// </summary>
        public void OnAcknowledged(int connectionId, uint tick)
        {
            if (!_entries.TryGetValue(connectionId, out var entry))
            {
                return;
            }

            if (entry.Current.Contains(tick))
            {
                entry.Current.Acknowledge(tick);
            }
            else if (entry.HasPrevious && entry.Previous.Contains(tick))
            {
                entry.Previous.Acknowledge(tick);
            }
            else
            {
                return;
            }

            _entries[connectionId] = entry;
        }

        /// <summary>
        /// <paramref name="connectionId"/> despawned the player: it no longer draws it at any view time, so no later
        /// shot of it may hit the player. Forgets the acknowledgements of both runs (a run that is acknowledged again
        /// later, after a re-spawn, counts from that acknowledgement only). Reported on the reliable channel like the
        /// shots, so every shot fired while the client still drew the player arrives before this, and the server decides
        /// a shot's targets when it arrives (a shot that waits for its input keeps that snapshot), so this never turns
        /// such a shot into a miss.
        /// </summary>
        public void OnStoppedDrawing(int connectionId)
        {
            if (!_entries.TryGetValue(connectionId, out var entry))
            {
                return;
            }

            entry.Current.Acknowledged = false;
            entry.Previous.Acknowledged = false;
            _entries[connectionId] = entry;
        }

        /// <summary>
        /// True when <paramref name="connectionId"/> was sent the states a client needs to draw the player at
        /// <paramref name="view"/>: the state of <c>view.Tick</c> and, for a non-zero alpha, of <c>view.Tick + 1</c>,
        /// in one unbroken run, at or after the tick the client acknowledged for that run.
        /// </summary>
        public bool WasSent(int connectionId, ViewTime view)
        {
            if (!_entries.TryGetValue(connectionId, out var entry))
            {
                return false;
            }

            var last = view.Alpha > 0f ? view.Tick + 1u : view.Tick;
            return entry.Current.Covers(view.Tick, last) || (entry.HasPrevious && entry.Previous.Covers(view.Tick, last));
        }

        /// <summary>Forgets connections whose newest sent tick is older than <paramref name="oldestTick"/>.</summary>
        public void Prune(uint oldestTick)
        {
            _stale.Clear();
            foreach (var pair in _entries)
            {
                if (pair.Value.Current.Last < oldestTick)
                {
                    _stale.Add(pair.Key);
                }
            }

            foreach (var key in _stale)
            {
                _entries.Remove(key);
            }
        }

        public void Clear() => _entries.Clear();
    }

    /// <summary>
    /// One player's state as it goes on the wire (<see cref="PlayerStateCodec"/>): feet on the
    /// <see cref="PoseQuantization"/> grid, packed yaw and pitch, and the discrete <see cref="PoseFlags"/>.
    /// </summary>
    public struct QuantizedPose
    {
        public int ObjectId;
        public Vector3Int Feet;
        public ushort Yaw;

        /// <summary>-90..90 degrees in 0..255 (<see cref="PoseQuantization.PackPitch"/>).</summary>
        public byte Pitch;

        public PoseFlags Flags;
    }

    /// <summary>
    /// The remote-player state stream sends feet on a grid of <see cref="Step"/> metres and yaw in 16 bits, and the
    /// server records exactly those dequantized values in its hitbox history, so the client's interpolation and the
    /// server's rewind still start from bit-identical states. Within one message the feet are sent as offsets from the
    /// first entry, which must fit 16 bits per axis (<see cref="FitsOffset"/>, +-256 m: two players seen by the same
    /// client are at most about 2 x 88 m apart); <see cref="TakeChunk"/> splits a client's entries into messages that
    /// fit both that and a size limit.
    /// </summary>
    public static class PoseQuantization
    {
        /// <summary>Grid step, metres (a power of two, so grid values convert to floats exactly).</summary>
        public const float Step = 1f / 128f;

        private const float StepsPerMetre = 128f;

        /// <summary>Grid coordinates are clamped to this (2^24 - 1), so <see cref="FromGrid"/> is exact (+-131 km).</summary>
        public const int MaxGrid = (1 << 24) - 1;

        public static Vector3Int ToGrid(Vector3 feet) => new Vector3Int(ToGrid(feet.x), ToGrid(feet.y), ToGrid(feet.z));

        private static int ToGrid(float metres)
        {
            var steps = metres * StepsPerMetre;
            if (!(steps > -MaxGrid)) // also NaN
            {
                return float.IsNaN(steps) ? 0 : -MaxGrid;
            }

            return steps >= MaxGrid ? MaxGrid : Mathf.RoundToInt(steps);
        }

        public static Vector3 FromGrid(Vector3Int grid) => new Vector3(grid.x * Step, grid.y * Step, grid.z * Step);

        /// <summary>The feet a client receives for <paramref name="feet"/> (what the server records).</summary>
        public static Vector3 Quantize(Vector3 feet) => FromGrid(ToGrid(feet));

        public static ushort PackYaw(float yaw) => (ushort)Mathf.RoundToInt(Mathf.Repeat(yaw, 360f) * (65536f / 360f));

        public static float UnpackYaw(ushort yaw) => yaw * (360f / 65536f);

        /// <summary>The yaw a client receives for <paramref name="yaw"/> (what the server records).</summary>
        public static float QuantizeYaw(float yaw) => UnpackYaw(PackYaw(yaw));

        /// <summary>
        /// Pitch range on the wire, degrees. Fixed (not the definition's limits), so tuning can never change the format.
        /// 180 / 255 = about 0.71 degrees per step.
        /// </summary>
        public const float MaxPitch = 90f;

        /// <summary>-90..90 degrees (clamped; NaN = 0) to 0..255.</summary>
        public static byte PackPitch(float pitch)
        {
            if (float.IsNaN(pitch))
            {
                pitch = 0f;
            }

            var clamped = Mathf.Clamp(pitch, -MaxPitch, MaxPitch);
            return (byte)Mathf.RoundToInt((clamped + MaxPitch) * (255f / (2f * MaxPitch)));
        }

        public static float UnpackPitch(byte pitch) => pitch * (2f * MaxPitch / 255f) - MaxPitch;

        /// <summary>The pitch a client receives for <paramref name="pitch"/> (what the server records).</summary>
        public static float QuantizePitch(float pitch) => UnpackPitch(PackPitch(pitch));

        /// <summary>
        /// The broadcast entry of a player in <paramref name="state"/>: feet, yaw and pitch quantized, plus the flags
        /// (posture, aiming, airborne = not grounded, vaulting = a vault is running (step S12), sprinting, and ADR 005
        /// W11: <paramref name="fired"/> = the weapon step of this tick fired or started a swing, reloading = the armed
        /// weapon's phase is <see cref="Combat.WeaponPhase.Reloading"/>). A vaulting player keeps its Stand posture, so
        /// its hitboxes are the standing ones at the interpolated feet.
        /// </summary>
        public static QuantizedPose Quantize(int objectId, in MotorState state, bool fired = false) => new QuantizedPose
        {
            ObjectId = objectId,
            Feet = ToGrid(state.Position),
            Yaw = PackYaw(state.Yaw),
            Pitch = PackPitch(state.Pitch),
            Flags = PoseFlagBits.Pack(state.Posture, state.Aiming, airborne: !state.Grounded,
                vaulting: state.VaultTicksLeft > 0,
                state.Sprinting, fired,
                reloading: state.Armed && state.Weapon.Phase == Combat.WeaponPhase.Reloading),
        };

        /// <summary>
        /// The state a client stores for a received entry, and exactly what the server records in its hitbox history for
        /// the same entry (feet, yaw and pitch dequantized, flags as sent).
        /// </summary>
        public static PoseSample Dequantize(uint tick, in QuantizedPose pose) => new PoseSample
        {
            Tick = tick,
            Feet = FromGrid(pose.Feet),
            Yaw = UnpackYaw(pose.Yaw),
            Pitch = UnpackPitch(pose.Pitch),
            Flags = pose.Flags & PoseFlags.Known,
        };

        /// <summary>True when <paramref name="feet"/> - <paramref name="origin"/> fits a signed 16-bit value per axis.</summary>
        public static bool FitsOffset(Vector3Int feet, Vector3Int origin) =>
            FitsShort((long)feet.x - origin.x) && FitsShort((long)feet.y - origin.y) && FitsShort((long)feet.z - origin.z);

        private static bool FitsShort(long value) => value >= short.MinValue && value <= short.MaxValue;

        /// <summary>
        /// Moves into <paramref name="chunk"/> (cleared first) the entries of <paramref name="pending"/> that fit one
        /// message: at most <paramref name="maxCount"/>, each within <see cref="FitsOffset"/> of the first pending entry
        /// (the message's origin). The others stay in <paramref name="pending"/>, in order. Returns the chunk size, at
        /// least 1 while anything is pending.
        /// </summary>
        public static int TakeChunk(List<QuantizedPose> pending, List<QuantizedPose> chunk, int maxCount)
        {
            chunk.Clear();
            if (pending.Count == 0)
            {
                return 0;
            }

            maxCount = Math.Max(1, maxCount);
            var origin = pending[0].Feet;
            var kept = 0;
            for (var i = 0; i < pending.Count; i++)
            {
                var pose = pending[i];
                if (chunk.Count < maxCount && FitsOffset(pose.Feet, origin))
                {
                    chunk.Add(pose);
                }
                else
                {
                    pending[kept++] = pose;
                }
            }

            pending.RemoveRange(kept, pending.Count - kept);
            return chunk.Count;
        }
    }
}
