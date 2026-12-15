using Game.Net;
using UnityEngine;

namespace Game.Player
{
    /// <summary>Produces one <see cref="PlayerInput"/> per network tick for the locally controlled player.</summary>
    public interface IPlayerInputSource
    {
        /// <param name="position">The player's current (predicted) position.</param>
        /// <param name="dt">Tick length in seconds.</param>
        PlayerInput Sample(Vector3 position, float dt);
    }

    /// <summary>
    /// Headless load-test input: runs in a random direction for a few seconds, turns, sometimes jumps, holds the trigger
    /// for a short spell (<see cref="MinTriggerTicks"/>-<see cref="MaxTriggerTicks"/> ticks, own random stream) every few
    /// seconds (ADR 005: the weapon byte, aim, reloads and switches are added by the netcode adapter's BotAim; never
    /// while Sprint is held, which the trigger would release), and heads back towards the map centre when it
    /// strays too far. About every third leg is a sprint leg (ADR 003 step S7): Sprint held straight forward, standing,
    /// without Aim (which would stop it), for <see cref="SprintLegExtraSeconds"/> more than a normal leg, longer than a full stamina bar
    /// lasts, so the bot sprints to exhaustion and then in short bursts each time it has recovered to the restart
    /// threshold (exactly the ticks where a misprediction would show). It also exercises the rest of the input
    /// (step S4): pitch sweeps up and down, Aim is held for spells of a second or two, and some legs walk (Walk button)
    /// or crouch (<see cref="PlayerInput.RequestedPosture"/>). In strafe mode it is a shooting target (ADR 001 M6) that
    /// strafes left and right with a full stick at run speed (no sprint: sprint is forward only), at
    /// <see cref="StrafeSpeed"/>, sweeps its pitch and never fires, aims or crouches. Deterministic for a given seed
    /// (the extra input uses its own random stream, so walking, sprinting, jumping and firing follow the same random
    /// sequence as before it existed). Crouch legs never jump (a jump would stand the bot up, step S8). With a
    /// <see cref="BotRoute"/> (the grey box's crouch tunnel), about a quarter of the legs (own random stream again) walk
    /// to one end of the route, crouch into the tunnel, ask to stand from its middle on (refused under the ceiling) and
    /// stand up as they come out: the ticks where a stand-up is refused and then allowed. With a vault lane
    /// (<see cref="BotRoute.VaultLaneName"/>, step S12), about a fifth of the remaining legs (own random stream) run to the
    /// lane's start and then at each obstacle in turn, standing, half of them sprinting, and press Jump within
    /// <see cref="VaultJumpDistance"/> of its face: vaults over the thin walls and onto the deep box, and a plain jump at
    /// the last one, which is too high to vault.
    /// </summary>
    public sealed class BotInputSource : IPlayerInputSource
    {
        /// <summary>A sprint leg lasts this much longer than a normal one (2-5 s): 8-11 s, more than a full stamina bar.</summary>
        public const float SprintLegExtraSeconds = 6f;

        private const float MaxDistanceFromCentre = 120f;
        private const float StrafeLegSeconds = 2f;
        private const float MinFireInterval = 1.5f;
        private const float MaxFireInterval = 4f;

        /// <summary>A trigger spell holds the trigger this many ticks (0.2-0.5 s: a short auto burst, one press).</summary>
        public const int MinTriggerTicks = 6;

        public const int MaxTriggerTicks = 15;

        /// <summary>Pitch sweep: a triangle wave between these limits (degrees, positive down) over this many ticks.</summary>
        private const float SweepMinPitch = -30f;
        private const float SweepMaxPitch = 45f;
        private const int SweepPeriodTicks = 180;

        private readonly System.Random _random;
        private readonly System.Random _extras; // pitch phase, aim, walk, crouch
        private readonly bool _strafe;
        private float _yaw;
        private float _legTimeLeft;
        private float _fireTimeLeft;
        private int _triggerTicksLeft;
        private readonly System.Random _triggerRandom;
        private bool _sprint;
        private float _strafeSign = 1f;
        private int _ticks;
        private int _aimTicksLeft;
        private int _aimPauseTicksLeft;
        private bool _walk;
        private Posture _posture = Posture.Stand;
        private readonly BotRoute _route;
        private readonly System.Random _routeRandom;
        private int _routeStage = -1; // -1: not on the route; else the index of the route point being walked to
        private bool _routeReversed;
        private float _routeTimeLeft;

        /// <summary>A route leg gives up after this long (stuck on the structure while walking to its start).</summary>
        public const float RouteLegSeconds = 30f;

        /// <summary>A route point counts as reached within this horizontal distance, metres.</summary>
        public const float RoutePointRadius = 0.75f;

        /// <summary>
        /// On the vault lane, Jump is pressed once the feet are this close (horizontally) to the next obstacle's face
        /// point, metres: inside the vault's knee probe reach (0.8 m) even at sprint speed (0.23 m per tick).
        /// </summary>
        public const float VaultJumpDistance = 0.7f;

        private readonly BotRoute _vaultRoute;
        private readonly System.Random _vaultRandom;
        private int _vaultStage = -1; // -1: not on the vault lane; else the index of the lane point being run to
        private bool _vaultSprint;
        private float _vaultTimeLeft;

        /// <summary>Jump presses at a vault lane obstacle (for tests and logs).</summary>
        public int VaultJumps { get; private set; }

        public BotInputSource(int seed, bool strafe, float initialYaw, BotRoute route = null, BotRoute vaultRoute = null)
        {
            _vaultRoute = vaultRoute != null && vaultRoute.Points.Length >= 2 ? vaultRoute : null;
            _vaultRandom = new System.Random(unchecked(seed * 197 + 41));
            _triggerRandom = new System.Random(unchecked(seed * 263 + 53));
            _random = new System.Random(seed);
            _extras = new System.Random(unchecked(seed * 31 + 7));
            _route = route != null && route.Points.Length >= 3 ? route : null;
            _routeRandom = new System.Random(unchecked(seed * 131 + 29));
            _ticks = _extras.Next(0, SweepPeriodTicks);
            _aimPauseTicksLeft = _extras.Next(30, 150);
            _strafe = strafe;
            _yaw = initialYaw;
            _fireTimeLeft = NextFireInterval();
        }

        /// <summary>
        /// How fast a strafe target moves once it has accelerated (ADR 001 M6): run speed times the back/strafe
        /// multiplier (3.375 m/s with the defaults; it was a 5 m/s partial-stick sprint before sprint became forward only).
        /// </summary>
        public static float StrafeSpeed(in PlayerMotorSettings settings) => settings.RunSpeed * settings.BackStrafeMultiplier;

        /// <summary>The pitch sweep at tick count <paramref name="ticks"/>: a triangle wave, integer phase (exact).</summary>
        public static float SweepPitch(int ticks)
        {
            var phase = ticks % SweepPeriodTicks;
            var half = SweepPeriodTicks / 2;
            var t = phase < half ? phase / (float)half : (SweepPeriodTicks - phase) / (float)half;
            return SweepMinPitch + (SweepMaxPitch - SweepMinPitch) * t;
        }

        public PlayerInput Sample(Vector3 position, float dt)
        {
            _ticks++;
            var pitch = SweepPitch(_ticks);
            _legTimeLeft -= dt;
            if (_strafe)
            {
                if (_legTimeLeft <= 0f)
                {
                    _legTimeLeft = StrafeLegSeconds;
                    _strafeSign = -_strafeSign;
                }

                return new PlayerInput
                {
                    Move = new Vector2(_strafeSign, 0f),
                    Yaw = _yaw,
                    Pitch = pitch,
                };
            }

            var buttons = PlayerButtons.None;
            _fireTimeLeft -= dt;
            if (_fireTimeLeft <= 0f)
            {
                _fireTimeLeft = NextFireInterval();
                _triggerTicksLeft = _triggerRandom.Next(MinTriggerTicks, MaxTriggerTicks + 1);
            }

            if (_triggerTicksLeft > 0)
            {
                _triggerTicksLeft--;
                buttons |= PlayerButtons.Trigger;
            }

            if (_routeStage >= 0)
            {
                return RouteInput(position, dt, buttons, pitch);
            }

            if (_vaultStage >= 0)
            {
                return VaultLaneInput(position, dt, buttons, pitch);
            }

            if (_legTimeLeft <= 0f)
            {
                _legTimeLeft = 2f + (float)_random.NextDouble() * 3f;
                _sprint = _random.NextDouble() < 0.3;
                var flat = new Vector2(position.x, position.z);
                _yaw = flat.magnitude > MaxDistanceFromCentre
                    ? Mathf.Atan2(-flat.x, -flat.y) * Mathf.Rad2Deg + (float)(_random.NextDouble() * 60.0 - 30.0)
                    : (float)(_random.NextDouble() * 360.0);
                if (_random.NextDouble() < 0.2)
                {
                    buttons |= PlayerButtons.Jump;
                }

                _walk = _extras.NextDouble() < 0.2;
                _posture = _extras.NextDouble() < 0.15 ? Posture.Crouch : Posture.Stand;
                if (_sprint)
                {
                    // Long enough to empty a full bar: sprint to exhaustion, then bursts at the restart threshold.
                    _legTimeLeft += SprintLegExtraSeconds;
                    _posture = Posture.Stand;
                }

                if (_posture == Posture.Crouch)
                {
                    buttons &= ~PlayerButtons.Jump; // a jump would stand a crouched bot up (step S8)
                }

                if (_route != null && _routeRandom.NextDouble() < 0.25)
                {
                    _routeReversed = _routeRandom.NextDouble() < 0.5;
                    _routeStage = 0;
                    _routeTimeLeft = RouteLegSeconds;
                    _legTimeLeft = 0f; // a new random leg after the route
                    return RouteInput(position, dt, buttons & ~PlayerButtons.Jump, pitch);
                }

                if (_vaultRoute != null && _vaultRandom.NextDouble() < 0.2)
                {
                    _vaultSprint = _vaultRandom.NextDouble() < 0.5;
                    _vaultStage = 0;
                    _vaultTimeLeft = RouteLegSeconds;
                    _legTimeLeft = 0f; // a new random leg after the lane
                    _posture = Posture.Stand;
                    return VaultLaneInput(position, dt, buttons & ~PlayerButtons.Jump, pitch);
                }
            }

            if (_sprint)
            {
                buttons |= PlayerButtons.Sprint;
                buttons &= ~PlayerButtons.Trigger; // the trigger would release the sprint (ADR 005)
            }

            if (_walk)
            {
                buttons |= PlayerButtons.Walk; // the gait once an exhausted sprint is refused
            }

            // Always advanced, so the aim spells do not depend on the sprint legs; never held while sprinting.
            if (UpdateAim() && !_sprint)
            {
                buttons |= PlayerButtons.Aim;
            }

            return new PlayerInput
            {
                Move = Vector2.up,
                Yaw = _yaw,
                Pitch = pitch,
                Buttons = buttons,
                RequestedPosture = _posture,
            };
        }

        /// <summary>
        /// One tick of a route leg: run (standing) to the route's first point, crouch from the second (the entrance) to
        /// the third (the middle), then ask to stand (refused while under the ceiling) and go on to the last one. Fire
        /// and the aim spells go on as on any leg; no sprint, no jump. Gives up after <see cref="RouteLegSeconds"/>.
        /// </summary>
        private PlayerInput RouteInput(Vector3 position, float dt, PlayerButtons buttons, float pitch)
        {
            var points = _route.Points;
            var count = points.Length;
            Vector3 Point(int stage) => points[_routeReversed ? count - 1 - stage : stage];

            var flat = new Vector2(position.x, position.z);
            var target = Point(_routeStage);
            if (Vector2.Distance(flat, new Vector2(target.x, target.z)) < RoutePointRadius)
            {
                _routeStage++;
            }

            _routeTimeLeft -= dt;
            if (_routeStage >= count || _routeTimeLeft <= 0f)
            {
                _routeStage = -1;
                _posture = Posture.Stand;
            }
            else
            {
                target = Point(_routeStage);
                _yaw = Mathf.Atan2(target.x - position.x, target.z - position.z) * Mathf.Rad2Deg;

                // Crouched from the entrance (point 1 reached) to the middle (point 2); then standing is requested.
                _posture = _routeStage == 2 ? Posture.Crouch : Posture.Stand;
            }

            if (UpdateAim())
            {
                buttons |= PlayerButtons.Aim;
            }

            return new PlayerInput
            {
                Move = Vector2.up,
                Yaw = _yaw,
                Pitch = pitch,
                Buttons = buttons & ~(PlayerButtons.Jump | PlayerButtons.Sprint | PlayerButtons.Walk),
                RequestedPosture = _posture,
            };
        }

        /// <summary>
        /// One tick of a vault lane leg: run (standing, no aim, Sprint held on half of the legs once at the start) to the
        /// lane's first point, then at each obstacle's face point in turn, pressing Jump once within
        /// <see cref="VaultJumpDistance"/> of it. Fire goes on (no shot in a vault tick). Ends after the last obstacle or
        /// after <see cref="RouteLegSeconds"/>.
        /// </summary>
        private PlayerInput VaultLaneInput(Vector3 position, float dt, PlayerButtons buttons, float pitch)
        {
            var points = _vaultRoute.Points;
            var flat = new Vector2(position.x, position.z);
            var target = points[_vaultStage];
            var distance = Vector2.Distance(flat, new Vector2(target.x, target.z));
            var jump = false;
            if (_vaultStage == 0)
            {
                if (distance < RoutePointRadius)
                {
                    _vaultStage++;
                }
            }
            else if (distance < VaultJumpDistance)
            {
                jump = true;
                VaultJumps++;
                _vaultStage++;
            }

            _vaultTimeLeft -= dt;
            if (_vaultStage >= points.Length || _vaultTimeLeft <= 0f)
            {
                _vaultStage = -1;
            }
            else
            {
                target = points[_vaultStage];
                _yaw = Mathf.Atan2(target.x - position.x, target.z - position.z) * Mathf.Rad2Deg;
            }

            UpdateAim(); // advanced as on every leg, never held here (aiming slows the run and stops a sprint)
            buttons &= ~(PlayerButtons.Jump | PlayerButtons.Sprint | PlayerButtons.Walk | PlayerButtons.Aim);
            if (jump)
            {
                buttons |= PlayerButtons.Jump;
            }

            if (_vaultSprint && _vaultStage != 0)
            {
                buttons |= PlayerButtons.Sprint;
                buttons &= ~PlayerButtons.Trigger; // the trigger would release the sprint (ADR 005)
            }

            return new PlayerInput
            {
                Move = Vector2.up,
                Yaw = _yaw,
                Pitch = pitch,
                Buttons = buttons,
                RequestedPosture = Posture.Stand,
            };
        }

        /// <summary>True while the bot walks a <see cref="BotRoute"/> (for tests and logs).</summary>
        public bool OnRoute => _routeStage >= 0;

        /// <summary>True while the bot runs the vault lane (for tests and logs).</summary>
        public bool OnVaultLane => _vaultStage >= 0;

        /// <summary>Aim held for 0.5-2 s, then released for 1-5 s (tick counts).</summary>
        private bool UpdateAim()
        {
            if (_aimTicksLeft > 0)
            {
                _aimTicksLeft--;
                if (_aimTicksLeft == 0)
                {
                    _aimPauseTicksLeft = _extras.Next(30, 150);
                }

                return true;
            }

            if (--_aimPauseTicksLeft <= 0)
            {
                _aimTicksLeft = _extras.Next(15, 60);
            }

            return false;
        }

        private float NextFireInterval() =>
            MinFireInterval + (float)_random.NextDouble() * (MaxFireInterval - MinFireInterval);
    }

    /// <summary>
    /// A path bots can be sent along (the grey box's crouch tunnel), walked in order or reversed: a point in front of one
    /// end, that end, the middle, the other end, a point past it. Bots crouch from the second point to the third and ask
    /// to stand after it. Built from a scene object's children (<see cref="FromScene"/>), so the input source needs no
    /// level knowledge.
    /// </summary>
    public sealed class BotRoute
    {
        /// <summary>The scene object whose children (in order) are the crouch tunnel route (made by the grey-box generator).</summary>
        public const string CrouchTunnelName = "BotRoute_CrouchTunnel";

        /// <summary>
        /// The scene object whose children are the vault lane (step S12, made by the grey-box generator): the lane's start,
        /// then the face point of each obstacle in order (the middle of its near face, on the ground).
        /// </summary>
        public const string VaultLaneName = "BotRoute_VaultLane";

        public readonly Vector3[] Points;

        public BotRoute(params Vector3[] points) => Points = points ?? new Vector3[0];

        /// <summary>The route under the scene object called <paramref name="name"/>, or null when there is none.</summary>
        public static BotRoute FromScene(string name = CrouchTunnelName)
        {
            var root = GameObject.Find(name);
            if (root == null)
            {
                return null;
            }

            var t = root.transform;
            var points = new Vector3[t.childCount];
            for (var i = 0; i < points.Length; i++)
            {
                points[i] = t.GetChild(i).position;
            }

            return new BotRoute(points);
        }
    }
}
