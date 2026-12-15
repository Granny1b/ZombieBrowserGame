using System;

namespace Game.Net
{
    /// <summary>
    /// Server: the bounded input catch-up of ADR 005 W22 (launch options <c>-inputCatchUp</c>, <c>-inputSlack</c>,
    /// <c>-inputWindowSeconds</c>, see <see cref="LaunchOptions"/>). Values only; <see cref="InputCatchUp"/> applies them.
    /// </summary>
    public struct InputCatchUpSettings
    {
        /// <summary>At most this many queued inputs beyond the tick's own one run in one server tick.</summary>
        public const int MaxExtraPerTick = 1;

        /// <summary>
        /// 6 (owner decision W27, 2026-12-15, from the VM runs in ADR 005 "Results: W22 VM rerun"): at 120 ms + jitter a
        /// depth of 3 drained the buffer that hides the jitter (20x more fallback ticks, 6-7x more owner corrections); 6
        /// kept the corrections of no catch-up and still stopped the queue from ratcheting up to its cap.
        /// </summary>
        public const int DefaultAboveDepth = 6;
        public const int DefaultSlack = 4;
        public const float DefaultWindowSeconds = 2f;

        /// <summary>Largest <see cref="AboveDepth"/>: one below FishNet's queue cap (15), where catching up still matters.</summary>
        public const int MaxAboveDepth = 14;

        /// <summary>Largest <see cref="Slack"/>.</summary>
        public const int MaxSlack = 16;

        /// <summary>
        /// Smallest <see cref="WindowSeconds"/>. A shorter window would let a client spend the slack again every window
        /// (the cumulative bound still holds), and an honest catch-up after a stall needs the stall inside the window.
        /// </summary>
        public const float MinWindowSeconds = 1f;

        /// <summary>Largest <see cref="WindowSeconds"/>.</summary>
        public const float MaxWindowSeconds = 10f;

        /// <summary>
        /// Catch up at all (<c>-inputCatchUp off</c> turns it off: one input per tick, FishNet's upstream behaviour). The
        /// step budget is kept either way (it only ever limits catch-up).
        /// </summary>
        public bool Enabled;

        /// <summary>
        /// <see cref="Enabled"/> was not given on the command line (or was <c>auto</c>) and follows the D8 fallback: on
        /// with <c>-inputFallback hold</c> (the default), off with <c>repeat</c> or <c>stand</c>. Measured in ADR 005
        /// ("Results: W22"): catch-up with <c>repeat</c> was worse than no catch-up (each late input lands a step ahead of
        /// the owner, and a 3-deep buffer leaves 5-6x more fallback ticks), with <c>hold</c> it was the best run.
        /// </summary>
        public bool Auto;

        /// <summary>
        /// One extra input runs while more than this many inputs waited before the tick's own one ran (the depth the
        /// <c>inputQueue</c> stats sample). 6 = the queue is trimmed back to 6 waiting before a tick (200 ms of buffer).
        /// </summary>
        public int AboveDepth;

        /// <summary>
        /// Step budget: how many motor steps a client may run beyond the server ticks that passed, since its first
        /// input and within every <see cref="WindowSeconds"/> window that ends on a caught-up input.
        /// </summary>
        public int Slack;

        /// <summary>
        /// Step budget: the sliding window (seconds of server ticks) a caught-up input must fit into: the steps run in the
        /// window, the extra one included, at most its ticks + <see cref="Slack"/>. A tick without a step (its input was
        /// late) pays for one extra input only while it is inside the window, so credit from a stall expires after this.
        /// </summary>
        public float WindowSeconds;

        /// <summary>The code default: auto; on with the D8 default <c>hold</c> once resolved by <see cref="ForFallback"/>.</summary>
        public static InputCatchUpSettings Default => new InputCatchUpSettings
        {
            Enabled = false,
            Auto = true,
            AboveDepth = DefaultAboveDepth,
            Slack = DefaultSlack,
            WindowSeconds = DefaultWindowSeconds,
        };

        /// <summary>Whether auto turns the catch-up on for this D8 fallback: only for <c>hold</c>.</summary>
        public static bool AutoEnabled(LostInputFallback fallback) => fallback == LostInputFallback.Hold;

        /// <summary>These settings with <see cref="Enabled"/> resolved for <paramref name="fallback"/> when <see cref="Auto"/>.</summary>
        public InputCatchUpSettings ForFallback(LostInputFallback fallback)
        {
            var resolved = this;
            if (Auto)
            {
                resolved.Enabled = AutoEnabled(fallback);
            }

            return resolved;
        }

        /// <summary>The window in server ticks (at least 1).</summary>
        public int WindowTicks(int tickRate) =>
            Math.Max(1, (int)Math.Round(Math.Max(0f, WindowSeconds) * Math.Max(1, tickRate)));

        /// <summary>
        /// For the launch line, e.g. <c>inputCatchUp=6(auto) slack=4 window=2s</c>, <c>inputCatchUp=off(auto) ...</c> with
        /// <c>repeat</c>, or <c>inputCatchUp=5 ...</c> when given.
        /// </summary>
        public string Describe() =>
            $"inputCatchUp={(Enabled ? AboveDepth.ToString(System.Globalization.CultureInfo.InvariantCulture) : "off")}" +
            (Auto ? "(auto)" : string.Empty) +
            $" slack={Slack} window={WindowSeconds.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)}s";
    }

    /// <summary>
    /// Server, one per player (ADR 005 W22): decides how many queued inputs of its client run in a server tick beyond the
    /// one the netcode runs every tick, and enforces the mandatory step budget against speed hacks.
    /// <para>
    /// Why: over WebSocket (TCP) a lost or reordered segment stalls the input stream; the server simulates those ticks
    /// without input (ADR 003 D8 fallback), the inputs then arrive in a burst and, consumed one per tick, stay queued: the
    /// queue only grows, every later input runs later on the server (other players see the player later, and a fire
    /// request waits longer for its input), until FishNet's cap drops the oldest. Measured on the VM (ADR 005, round 2
    /// queue gate). It does not change <c>tooOld</c>: a shot's age counts from the arrival of its fire request.
    /// </para>
    /// <para>
    /// Rule: after the tick's own input ran, one more runs in the same tick when more than
    /// <see cref="InputCatchUpSettings.AboveDepth"/> inputs waited before the tick (at most
    /// <see cref="InputCatchUpSettings.MaxExtraPerTick"/> = 1 extra per tick, so a burst is drained at double speed),
    /// and only within the step budget. A step is a motor (and weapon) step of the player: every input that runs, and
    /// every D8 fallback tick that repeated the last input (<c>repeat</c>, within <c>InputRepeatTicks</c>; the player
    /// moved as if an input ran, so the late input for that tick must not also run as an extra on top of it;
    /// <see cref="CountRepeatedStep"/>). A tick without a step (held with <c>hold</c>, or stopped) leaves a token that
    /// expires after <see cref="InputCatchUpSettings.WindowSeconds"/>; the player also has
    /// <see cref="InputCatchUpSettings.Slack"/> tokens once (they never come back). An extra input needs (a) a token
    /// (the oldest unexpired idle one, else one of the slack) and (b) room in the sliding window: the steps of the last
    /// <see cref="InputCatchUpSettings.WindowSeconds"/> of ticks (the current one included; fewer right after the first
    /// input), the extra counted, at most those ticks + slack. Nothing is counted before the player's first input, so
    /// loading or <c>WaitsForOwnerInput</c> earns nothing.
    /// </para>
    /// <para>
    /// What that guarantees: (a) since its first input the server never runs more steps of a player than elapsed ticks +
    /// slack; a client sending two inputs per tick (a speed hack) runs at the tick rate after its slack, for good, and
    /// credit from a stall expires 2 s after the stall. (b) Every 2 s window that ends on a caught-up input holds at most
    /// its ticks + slack steps. Not bounded by that: windows that start after a stall, because the tick's own input
    /// always runs. A client that stays silent for 2 s and then sends two inputs per tick runs 31 doubled ticks (about
    /// 1 s at double speed; the window ending on the last of them holds 64 steps) and later at most its slack, where the
    /// old bank allowed 64 doubled ticks (2 s). A shorter window (<c>-inputWindowSeconds</c>) shortens that burst and
    /// the stalls that can be caught up.
    /// </para>
    /// <para>
    /// The extra input is simulated as its own tick of the player's motor and weapon step (FishNet calls the replicate
    /// method once per input, in order), exactly what the owner predicted for that input tick, so reconciles still match.
    /// Pure; allocates only in <see cref="Configure"/>. EditMode tests in <c>InputCatchUpTests</c>.
    /// </para>
    /// </summary>
    public sealed class InputCatchUp
    {
        private InputCatchUpSettings _settings;
        private int _window;                           // window length in ticks
        private int[] _stepsAt = Array.Empty<int>();   // steps per tick of the window, by tick slot
        private int _index;                            // the current tick's slot in _stepsAt
        private int _windowTicks;                      // ticks in the window so far: min(_elapsed, _window)
        private int _windowSteps;                      // steps in the window
        private long[] _idle = Array.Empty<long>();    // unexpired, unspent idle tokens: the ticks that left them, oldest first
        private int _idleHead;
        private int _idleCount;
        private int _slackLeft;
        private long _elapsed;                         // ticks since the first input, its tick included
        private long _steps;                           // steps since the first input
        private int _stepsThisTick;
        private bool _started;

        public InputCatchUp(InputCatchUpSettings settings, int tickRate = NetworkTimings.ServerTickRate)
        {
            Configure(settings, tickRate);
        }

        public InputCatchUpSettings Settings => _settings;

        /// <summary>The window in ticks.</summary>
        public int WindowTicks => _window;

        /// <summary>Steps run since the player's first input (inputs and repeated fallback steps).</summary>
        public long Steps => _steps;

        /// <summary>Ticks since the player's first input, its tick included (0 before it).</summary>
        public long ElapsedTicks => _elapsed;

        /// <summary>Steps in the current window (the last <see cref="WindowTicks"/> ticks, the current one included).</summary>
        public int WindowSteps => _windowSteps;

        /// <summary>Unexpired idle tokens (ticks without a step in the window that no extra input spent yet).</summary>
        public int IdleTokens => _idleCount;

        /// <summary>Slack tokens not spent yet (they never come back).</summary>
        public int SlackLeft => _slackLeft;

        /// <summary>
        /// Credit as of the current tick: how many extra inputs both bounds would still allow if the rule allowed more
        /// than one per tick (tokens, limited by the window's room).
        /// </summary>
        public int Credit
        {
            get
            {
                var tokens = _idleCount + _slackLeft;
                if (!_started)
                {
                    return tokens;
                }

                return Math.Max(0, Math.Min(tokens, _windowTicks + _settings.Slack - _windowSteps));
            }
        }

        /// <summary>New settings; the budget starts over (as for a new player).</summary>
        public void Configure(InputCatchUpSettings settings, int tickRate = NetworkTimings.ServerTickRate)
        {
            settings.AboveDepth = Math.Max(0, settings.AboveDepth);
            settings.Slack = Math.Max(0, settings.Slack);
            _settings = settings;
            _window = settings.WindowTicks(tickRate);
            if (_stepsAt.Length != _window)
            {
                _stepsAt = new int[_window];
                _idle = new long[_window];
            }

            Reset();
        }

        /// <summary>A new player (spawn or respawn): nothing counted until its first input runs; the slack is full.</summary>
        public void Reset()
        {
            Array.Clear(_stepsAt, 0, _stepsAt.Length);
            _index = 0;
            _windowTicks = 0;
            _windowSteps = 0;
            _idleHead = 0;
            _idleCount = 0;
            _slackLeft = _settings.Slack;
            _elapsed = 0;
            _steps = 0;
            _stepsThisTick = 0;
            _started = false;
        }

        /// <summary>
        /// Once per server tick, before the player's input runs (nothing before its first input): the tick before leaves
        /// an idle token when it ran no step, tokens older than the window expire, and the window moves on by one tick.
        /// </summary>
        public void BeginTick()
        {
            if (!_started)
            {
                return;
            }

            if (_stepsThisTick == 0)
            {
                PushIdle(_elapsed);
            }

            _stepsThisTick = 0;
            _elapsed++;
            while (_idleCount > 0 && _idle[_idleHead] <= _elapsed - _window)
            {
                PopIdle(); // left more than a window ago: expired
            }

            _index = (_index + 1) % _window;
            _windowSteps -= _stepsAt[_index];
            _stepsAt[_index] = 0;
            if (_windowTicks < _window)
            {
                _windowTicks++;
            }
        }

        /// <summary>
        /// A D8 fallback tick that repeated the player's last input (the motor moved as if an input ran): a step, so the
        /// tick leaves no idle token and the late input for it cannot also run as an extra on top. Ignored before the
        /// first input.
        /// </summary>
        public void CountRepeatedStep()
        {
            if (_started)
            {
                Count();
            }
        }

        /// <summary>
        /// The tick's own queued input ran and <paramref name="queued"/> more are waiting: counts the input that ran and
        /// returns how many of the waiting ones run now (0 or 1; one returned is counted and paid for).
        /// <paramref name="throttled"/> is true when the rule asked for one but the step budget had none.
        /// </summary>
        public int AfterConsume(int queued, out bool throttled)
        {
            throttled = false;
            if (!_started)
            {
                _started = true; // the first input: its tick is the first of the budget
                _elapsed = 1;
                _windowTicks = 1;
            }

            Count(); // the tick's own input
            if (!_settings.Enabled || queued <= 0 || queued + 1 <= _settings.AboveDepth)
            {
                return 0;
            }

            if (_idleCount + _slackLeft <= 0 || _windowSteps + 1 > _windowTicks + _settings.Slack)
            {
                throttled = true;
                return 0;
            }

            if (_idleCount > 0)
            {
                PopIdle(); // the oldest idle token: the one that would expire first
            }
            else
            {
                _slackLeft--;
            }

            Count();
            return InputCatchUpSettings.MaxExtraPerTick;
        }

        private void Count()
        {
            _stepsAt[_index]++;
            _windowSteps++;
            _steps++;
            _stepsThisTick++;
        }

        private void PushIdle(long tick)
        {
            if (_idleCount == _idle.Length)
            {
                PopIdle(); // cannot happen (tokens expire after the window), but never overrun
            }

            _idle[(_idleHead + _idleCount) % _idle.Length] = tick;
            _idleCount++;
        }

        private void PopIdle()
        {
            _idleHead = (_idleHead + 1) % _idle.Length;
            _idleCount--;
        }
    }
}
