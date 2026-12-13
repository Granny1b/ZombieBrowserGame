using FishNet.Object;
using UnityEngine;

namespace Game.Net.FishNet
{
    /// <summary>
    /// Debug hitscan for the lag-compensation test (ADR 001 M6). The owner sends a <see cref="FireRequest"/>
    /// (origin, direction, the server tick it was looking at) plus, for the log only, what it believes it hit
    /// (<see cref="FireClaim"/>: a raycast against the hitboxes of the players it draws). The server hands both to
    /// <see cref="NetServices.HitValidation"/>, which rewinds, raycasts, restores and logs client vs server.
    /// Players aim with the camera centre; bots aim at the nearest player they see, with a little spread.
    /// </summary>
    [RequireComponent(typeof(FishNetPredictedMotor))]
    public sealed class FishNetDebugFire : NetworkBehaviour
    {
        [Tooltip("Bots: random aim error, degrees (each axis), so some shots miss.")]
        [SerializeField] private float _botSpreadDegrees = 0.5f;

        private FishNetPredictedMotor _motor;
        private System.Random _random;
        private uint _lastServerFireTick;
        private bool _warnedNoValidation;

        /// <summary>Owner: shots sent, and how many of them the client saw as hits.</summary>
        public int ShotsFired { get; private set; }

        public int ClaimedHits { get; private set; }

        /// <summary>
        /// Ticks between the newest server state a client has and what it shows of other players. 0: with state
        /// forwarding FishNet replays other players' forwarded inputs up to the newest received server tick, and the
        /// smoothing only follows that. Measured in the U4 smoke test (server log "closest tick"): with a 3-tick delay
        /// the client's view was +2..+4 ticks (mode +3) ahead of the rewound pose. Re-measure when prediction or
        /// smoothing settings change.
        /// </summary>
        public const int ViewDelayTicks = 0;

        private void Awake() => _motor = GetComponent<FishNetPredictedMotor>();

        /// <summary>Owner, once per tick with Fire pressed (called by the motor before it simulates the tick).</summary>
        public void Fire(PlayerInput input)
        {
            if (!IsOwner)
            {
                return;
            }

            var origin = _motor.State.Position + Vector3.up * HitboxLayout.EyeHeight;
            var direction = Aim(origin, input.Yaw);
            var claim = ClaimHit(origin, direction);
            var request = new FireRequest { Origin = origin, Direction = direction, Tick = ViewTick() };

            ShotsFired++;
            if (claim.IsHit)
            {
                ClaimedHits++;
            }

            FireServerRpc(request, claim);
        }

        [ServerRpc]
        private void FireServerRpc(FireRequest request, FireClaim claim)
        {
            var service = NetServices.HitValidation;
            if (service == null)
            {
                if (!_warnedNoValidation)
                {
                    Debug.LogWarning("[Fire] no hit validation service in this build; debug fire ignored.");
                    _warnedNoValidation = true;
                }

                return;
            }

            var tick = TimeManager.Tick;
            if (tick == _lastServerFireTick)
            {
                return; // at most one shot per player and tick
            }

            _lastServerFireTick = tick;
            service.ValidateFire(ObjectId, OwnerId, _motor.State.Position, new NetTick(tick), request, claim);
        }

        /// <summary>The server tick whose state the client shows for other players right now.</summary>
        private uint ViewTick()
        {
            var newest = IsServerStarted ? TimeManager.Tick : TimeManager.LastPacketTick.LastRemoteTick;
            return newest > ViewDelayTicks ? newest - ViewDelayTicks : 0u;
        }

        private Vector3 Aim(Vector3 origin, float yaw)
        {
            var launch = NetServices.Launch;
            if (launch != null && launch.Mode == LaunchMode.Bot)
            {
                var target = NearestOtherPlayer(origin);
                var direction = target != null
                    ? (target.VisualPosition + Vector3.up * 1.2f - origin).normalized // torso height
                    : Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
                var spread = Quaternion.Euler(Spread(), Spread(), 0f);
                return (spread * direction).normalized;
            }

            // Third-person: shoot from the eye towards what the screen centre looks at.
            var camera = Camera.main;
            if (camera != null)
            {
                var aimPoint = camera.transform.position + camera.transform.forward * FireRequest.DebugRange;
                return (aimPoint - origin).normalized;
            }

            return Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
        }

        private float Spread()
        {
            _random ??= new System.Random(OwnerId * 104729 + 3); // per bot, repeatable
            return (float)(_random.NextDouble() * 2.0 - 1.0) * _botSpreadDegrees;
        }

        private FishNetPredictedMotor NearestOtherPlayer(Vector3 origin)
        {
            FishNetPredictedMotor nearest = null;
            var best = NetInterest.PlayerViewDistance * NetInterest.PlayerViewDistance;
            foreach (var other in FishNetPredictedMotor.Spawned)
            {
                if (other == _motor)
                {
                    continue;
                }

                var distance = (other.VisualPosition - origin).sqrMagnitude;
                if (distance < best)
                {
                    best = distance;
                    nearest = other;
                }
            }

            return nearest;
        }

        /// <summary>What this client sees: the hitboxes of the other players where they are drawn.</summary>
        private FireClaim ClaimHit(Vector3 origin, Vector3 direction)
        {
            var claim = FireClaim.Miss;
            var nearest = FireRequest.DebugRange;
            foreach (var other in FishNetPredictedMotor.Spawned)
            {
                if (other == _motor)
                {
                    continue;
                }

                var feet = other.VisualPosition;
                if (HitboxLayout.Raycast(feet, origin, direction, nearest, out var region, out var distance))
                {
                    nearest = distance;
                    claim = new FireClaim { TargetId = other.ObjectId, Region = region, Distance = distance, TargetFeet = feet };
                }
            }

            return claim;
        }
    }
}
