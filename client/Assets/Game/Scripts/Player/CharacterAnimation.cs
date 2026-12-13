using Game.Net;
using UnityEngine;

namespace Game.Player
{
    /// <summary>
    /// The Animator parameter names every character controller uses (ADR 003, "Animation"). Stable: the generated
    /// controller (<c>CharacterAnimatorGenerator</c>), <see cref="PlayerAnimationDriver"/> and any later placeholder
    /// or Synty controller share them, so a controller can be swapped without touching code.
    /// </summary>
    public static class CharacterAnimatorParameters
    {
        /// <summary>Float, m/s: velocity to the character's right (local X), smoothed.</summary>
        public const string MoveX = "MoveX";

        /// <summary>Float, m/s: velocity forward (local Z), smoothed. MoveX/MoveZ drive the 2D locomotion blend tree.</summary>
        public const string MoveZ = "MoveZ";

        /// <summary>Float, m/s: horizontal speed, smoothed.</summary>
        public const string Speed = "Speed";

        /// <summary>Bool: on the ground (after the driver's short airborne grace period).</summary>
        public const string Grounded = "Grounded";

        /// <summary>Trigger: took off with upward speed (a jump).</summary>
        public const string Jump = "Jump";

        /// <summary>Trigger: landed after being airborne.</summary>
        public const string Land = "Land";

        /// <summary>Int, reserved: <see cref="Game.Net.Posture"/> (crouch states arrive with step S8).</summary>
        public const string Posture = "Posture";

        /// <summary>Float, reserved: aim pitch in degrees for the procedural upper-body pitch (round 3, ADR 003 D6).</summary>
        public const string AimPitch = "AimPitch";

        /// <summary>Every name above, for generators and tests.</summary>
        public static readonly string[] All = { MoveX, MoveZ, Speed, Grounded, Jump, Land, Posture, AimPitch };
    }

    /// <summary>
    /// What the animation of one character is driven from in a frame: gameplay state, never root motion and never
    /// replicated Animator state. The owner and a host fill it from the simulated <see cref="MotorState"/>; a remote view
    /// from the interpolated poses (<see cref="CharacterAnimationMath.SampleRemote"/>).
    /// </summary>
    public struct CharacterAnimInput
    {
        /// <summary>World velocity, m/s (y = vertical).</summary>
        public Vector3 Velocity;

        /// <summary>Facing, degrees around +Y (0 = +Z); <see cref="Velocity"/> is made local to it.</summary>
        public float Yaw;

        /// <summary>False while airborne (owner/host: <see cref="MotorState.Grounded"/>; remote: estimated).</summary>
        public bool Grounded;

        public Posture Posture;

        /// <summary>Degrees, positive = looking up. Reserved (no upper-body pitch yet).</summary>
        public float AimPitch;
    }

    /// <summary>A remote player's airborne estimate at one view time (<see cref="CharacterAnimationMath.EstimateAirborne"/>).</summary>
    public enum AirborneEstimate : byte
    {
        /// <summary>The received states needed are missing (lost or not arrived yet): keep the previous estimate.</summary>
        Unknown,

        Grounded,
        Airborne,
    }

    /// <summary>What <see cref="GroundedEdgeDetector.Update"/> saw this frame.</summary>
    public enum GroundedEdge : byte
    {
        None,

        /// <summary>Left the ground rising: set the Jump trigger.</summary>
        Jump,

        /// <summary>Airborne for longer than the grace period without rising (stepped off a ledge): Grounded false only.</summary>
        Fall,

        /// <summary>Back on the ground: set the Land trigger.</summary>
        Land,
    }

    /// <summary>
    /// Turns a raw grounded signal into the Animator's Grounded bool and Jump/Land edges. A short airborne spell without
    /// upward speed (walking down a step, a CharacterController flicker on a slope, a noisy remote estimate) is ignored
    /// for <see cref="UngroundedDelay"/> seconds; rising faster than <see cref="JumpSpeed"/> is a jump at once.
    /// Pure, one per character.
    /// </summary>
    public sealed class GroundedEdgeDetector
    {
        /// <summary>Seconds a character must be airborne without rising before Grounded turns false.</summary>
        public float UngroundedDelay = 0.12f;

        /// <summary>Upward speed (m/s) that marks a take-off as a jump.</summary>
        public float JumpSpeed = 1f;

        private float _airTime;

        /// <summary>The Animator's Grounded value.</summary>
        public bool Grounded { get; private set; } = true;

        public void Reset(bool grounded)
        {
            Grounded = grounded;
            _airTime = 0f;
        }

        public GroundedEdge Update(bool grounded, float verticalVelocity, float dt)
        {
            if (Grounded)
            {
                if (grounded)
                {
                    _airTime = 0f;
                    return GroundedEdge.None;
                }

                _airTime += Mathf.Max(0f, dt);
                if (verticalVelocity > JumpSpeed)
                {
                    Grounded = false;
                    return GroundedEdge.Jump;
                }

                if (_airTime >= UngroundedDelay)
                {
                    Grounded = false;
                    return GroundedEdge.Fall;
                }

                return GroundedEdge.None;
            }

            if (!grounded)
            {
                return GroundedEdge.None;
            }

            Grounded = true;
            _airTime = 0f;
            return GroundedEdge.Land;
        }
    }

    /// <summary>The animation maths, pure (tested in <c>Game.Tests.EditMode.CharacterAnimationTests</c>).</summary>
    public static class CharacterAnimationMath
    {
        /// <summary>
        /// The horizontal part of <paramref name="worldVelocity"/> in the frame of a character facing
        /// <paramref name="yawDegrees"/>: x = to its right (MoveX), y = forward (MoveZ).
        /// </summary>
        public static Vector2 LocalPlanarVelocity(Vector3 worldVelocity, float yawDegrees)
        {
            var local = Quaternion.Euler(0f, -yawDegrees, 0f) * new Vector3(worldVelocity.x, 0f, worldVelocity.z);
            return new Vector2(local.x, local.z);
        }

        /// <summary>
        /// One frame of parameter smoothing: <paramref name="current"/> follows <paramref name="target"/> with
        /// SmoothDamp over <paramref name="smoothTime"/> seconds (0 or less = snap).
        /// </summary>
        public static Vector2 Smooth(Vector2 current, Vector2 target, ref Vector2 velocity, float smoothTime, float dt)
        {
            if (!(smoothTime > 0f) || !(dt > 0f))
            {
                velocity = Vector2.zero;
                return target;
            }

            return Vector2.SmoothDamp(current, target, ref velocity, smoothTime, Mathf.Infinity, dt);
        }

        /// <summary>
        /// Accepted deviation of a measured free-fall acceleration from gravity, as a share of |gravity|. It must cover
        /// the 1/128 m pose quantization (<see cref="QuantizationNoise"/>: 3.5 m/s² at 30 Hz with two-tick spacing) and
        /// stay below the bounds that keep a single kink in the height curve (a ramp crest) from passing
        /// <see cref="EstimateAirborne"/>: tolerance + noise &lt; |gravity| / 2. Both hold for |gravity| above about
        /// 14 m/s² (the default is 20); <c>CharacterAnimationTests</c> checks the default.
        /// </summary>
        public const float FreeFallTolerance = 0.25f;

        /// <summary>Consecutive free-fall windows that count as airborne without a take-off speed (kink-proof, see <see cref="EstimateAirborne"/>).</summary>
        public const int SustainedWindows = 4;

        /// <summary>Consecutive free-fall windows that count as airborne when the first one starts rising faster than <see cref="TakeOffSpeed"/>.</summary>
        public const int TakeOffWindows = 2;

        /// <summary>
        /// Worst-case error of a two-tick second difference (y0 - 2 y1 + y2) x (tickRate / 2)² from the 1/128 m pose
        /// quantization: each height is off by up to half a step, so 4 x half a step.
        /// </summary>
        public static float QuantizationNoise(float tickRate) =>
            4f * (0.5f * PoseQuantization.Step) * (0.5f * tickRate) * (0.5f * tickRate);

        /// <summary>
        /// True when the heights of three ticks, equally spaced, lie on a free-fall parabola: their second difference
        /// (y0 - 2 y1 + y2) x <paramref name="tickRate"/>² (the rate of the spacing) is within
        /// <see cref="FreeFallTolerance"/> of <paramref name="gravity"/> (negative). The simulation integrates gravity
        /// per tick, so an airborne player gives exactly <paramref name="gravity"/> plus quantization, flat ground and
        /// the inside of a ramp 0, a step or a landing a large spike, and a ramp's crest one short kink
        /// (<see cref="EstimateAirborne"/> needs several windows in a row, which a kink cannot give).
        /// </summary>
        public static bool IsFreeFall(float y0, float y1, float y2, float tickRate, float gravity)
        {
            if (!(gravity < 0f))
            {
                return false;
            }

            var acceleration = (y0 - 2f * y1 + y2) * tickRate * tickRate;
            return acceleration <= (1f - FreeFallTolerance) * gravity && acceleration >= (1f + FreeFallTolerance) * gravity;
        }

        /// <summary>
        /// The upward speed (m/s) above which <see cref="TakeOffWindows"/> free-fall windows suffice. A convex kink with
        /// climb rate c gives second differences of up to 2 c x tickRate / 4 (spread over neighbouring windows); two
        /// adjacent windows can both look like gravity only when c is below
        /// (|gravity| x (1 + tolerance) + quantization noise) x 4 / tickRate (3.8 m/s at the defaults), and the climb
        /// rate measured before a crest is at most c plus the quantization error of a two-tick speed (1/128 m x
        /// tickRate / 2, 0.12 m/s): 3.9 m/s in all. A jump rises at about 4.5 m/s over its first two ticks (jump speed
        /// 5.5); with a weaker jump only the <see cref="SustainedWindows"/> rule applies (later take-off detection).
        /// </summary>
        public static float TakeOffSpeed(float tickRate, float gravity) =>
            tickRate > 0f
                ? (Mathf.Abs(gravity) * (1f + FreeFallTolerance) + QuantizationNoise(tickRate)) * 4f / tickRate
                  + PoseQuantization.Step * tickRate / 2f
                : 0f;

        /// <summary>
        /// A remote player's motion at <paramref name="view"/>, from the interpolated poses it is drawn with:
        /// velocity = (feet(view) - feet(view - 1 tick)) x tick rate; airborne when it falls faster than
        /// <paramref name="fallingSpeed"/> (terminal speed has no acceleration), else <see cref="EstimateAirborne"/>.
        /// Returns false when the buffer is empty. An estimate until the broadcast carries an airborne flag (ADR 003,
        /// step S5); hold the previous value while it is <see cref="AirborneEstimate.Unknown"/>.
        /// </summary>
        public static bool SampleRemote(PoseBuffer poses, ViewTime view, float tickRate, float gravity, float fallingSpeed,
            out Vector3 velocity, out AirborneEstimate airborne)
        {
            velocity = Vector3.zero;
            airborne = AirborneEstimate.Unknown;
            if (poses == null || poses.Count == 0 || !poses.TrySample(view, out var feet, out _, out _))
            {
                return false;
            }

            if (view.Tick >= 1u && poses.TrySample(new ViewTime(view.Tick - 1u, view.Alpha), out var previous, out _, out _))
            {
                velocity = (feet - previous) * tickRate;
            }

            airborne = velocity.y < -Mathf.Abs(fallingSpeed)
                ? AirborneEstimate.Airborne
                : EstimateAirborne(poses, view.Tick, tickRate, gravity);
            return true;
        }

        /// <summary>
        /// Airborne estimate at view tick t from exact received heights (a bridged gap is a straight line, not a
        /// parabola). Window m = <see cref="IsFreeFall"/> over ticks m - 2, m, m + 2 (two-tick spacing quarters the
        /// quantization noise); windows m = t - 3 .. t + 1 are looked at (ticks t - 5 .. t + 3; the view lags the newest
        /// received tick by 3). Airborne when <see cref="SustainedWindows"/> consecutive windows are free fall, or
        /// <see cref="TakeOffWindows"/> are and the first starts rising faster than <see cref="TakeOffSpeed"/>. A ramp
        /// crest (or the top of a slope down) is one kink in the height curve: it bends at most three neighbouring windows,
        /// by 1x, 2x, 1x (or a spread of that), so never four in a row inside the tolerance, and two in a row only below
        /// the take-off speed. Grounded when that fails and one of windows t - 1 .. t + 1 is complete and not free fall;
        /// <see cref="AirborneEstimate.Unknown"/> when the missing states leave it open (two states lost in a row, or a
        /// stall in which the newest have not arrived): mid-air no complete window says "not free fall", so a gap never
        /// lands the character early. Take-off is seen one view tick after the last ground tick plus one (a jump) or after
        /// about five ticks of falling (stepping off a ledge); landing about two ticks early.
        /// </summary>
        public static AirborneEstimate EstimateAirborne(PoseBuffer poses, uint tick, float tickRate, float gravity)
        {
            if (poses == null || tick < 5u)
            {
                return AirborneEstimate.Unknown;
            }

            var takeOffSpeed = TakeOffSpeed(tickRate, gravity);
            var run = 0;
            var runTakesOff = false;
            var grounded = false;
            for (var offset = -3; offset <= 1; offset++)
            {
                var window = Window(poses, (uint)(tick + offset), tickRate, gravity, out var riseSpeed);
                if (window == WindowResult.FreeFall)
                {
                    if (run == 0)
                    {
                        runTakesOff = riseSpeed > takeOffSpeed;
                    }

                    run++;
                    if (run >= SustainedWindows || (runTakesOff && run >= TakeOffWindows))
                    {
                        return AirborneEstimate.Airborne;
                    }

                    continue;
                }

                run = 0;
                if (window == WindowResult.NotFreeFall && offset >= -1)
                {
                    grounded = true;
                }
            }

            return grounded ? AirborneEstimate.Grounded : AirborneEstimate.Unknown;
        }

        private enum WindowResult : byte
        {
            Missing,
            NotFreeFall,
            FreeFall,
        }

        private static WindowResult Window(PoseBuffer poses, uint centre, float tickRate, float gravity, out float riseSpeed)
        {
            riseSpeed = 0f;
            if (!(poses.TrySample(new ViewTime(centre - 2u, 0f), out var a, out _, out var ea) && ea
                  && poses.TrySample(new ViewTime(centre, 0f), out var b, out _, out var eb) && eb
                  && poses.TrySample(new ViewTime(centre + 2u, 0f), out var c, out _, out var ec) && ec))
            {
                return WindowResult.Missing;
            }

            riseSpeed = (b.y - a.y) * tickRate / 2f;
            return IsFreeFall(a.y, b.y, c.y, tickRate / 2f, gravity) ? WindowResult.FreeFall : WindowResult.NotFreeFall;
        }
    }
}
