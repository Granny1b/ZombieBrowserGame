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
    /// Headless load-test input: walks in a random direction for a few seconds, turns, sometimes sprints or jumps,
    /// presses Fire every few seconds (debug fire, aimed by the netcode adapter), and heads back towards the map
    /// centre when it strays too far. In strafe mode it is a shooting target (ADR 001 M6) that strafes left and right
    /// at <see cref="StrafeSpeed"/> and never fires. Deterministic for a given seed.
    /// </summary>
    public sealed class BotInputSource : IPlayerInputSource
    {
        /// <summary>Strafe target speed, metres per second (ADR 001 M6).</summary>
        public const float StrafeSpeed = 5f;

        private const float MaxDistanceFromCentre = 120f;
        private const float StrafeLegSeconds = 2f;
        private const float MinFireInterval = 1.5f;
        private const float MaxFireInterval = 4f;

        private readonly System.Random _random;
        private readonly bool _strafe;
        private readonly float _strafeInput;
        private float _yaw;
        private float _legTimeLeft;
        private float _fireTimeLeft;
        private bool _sprint;
        private float _strafeSign = 1f;

        /// <param name="sprintSpeed">The motor's sprint speed; strafing sprints with a partial stick so it moves at
        /// <see cref="StrafeSpeed"/>. 0 = <see cref="PlayerMotorSettings.Default"/>.</param>
        public BotInputSource(int seed, bool strafe, float initialYaw, float sprintSpeed = 0f)
        {
            _random = new System.Random(seed);
            _strafe = strafe;
            _yaw = initialYaw;
            if (sprintSpeed <= 0f)
            {
                sprintSpeed = PlayerMotorSettings.Default.SprintSpeed;
            }

            _strafeInput = Mathf.Min(1f, StrafeSpeed / sprintSpeed);
            _fireTimeLeft = NextFireInterval();
        }

        public PlayerInput Sample(Vector3 position, float dt)
        {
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
                    Move = new Vector2(_strafeSign * _strafeInput, 0f),
                    Yaw = _yaw,
                    Buttons = PlayerButtons.Sprint,
                };
            }

            var buttons = PlayerButtons.None;
            _fireTimeLeft -= dt;
            if (_fireTimeLeft <= 0f)
            {
                _fireTimeLeft = NextFireInterval();
                buttons |= PlayerButtons.Fire;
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
            }

            if (_sprint)
            {
                buttons |= PlayerButtons.Sprint;
            }

            return new PlayerInput { Move = Vector2.up, Yaw = _yaw, Buttons = buttons };
        }

        private float NextFireInterval() =>
            MinFireInterval + (float)_random.NextDouble() * (MaxFireInterval - MinFireInterval);
    }
}
