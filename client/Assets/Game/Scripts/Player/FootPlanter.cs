using UnityEngine;

namespace Game.Player
{
    /// <summary>
    /// Keeps a humanoid's feet where they stand (client-only, purely visual). The locomotion clips are blended and played at
    /// speeds they were not made for, so a foot on the ground slides a little, and a lot while the player starts, stops or
    /// turns on the spot. After the Animator wrote the frame, a foot whose toes the clip puts on the ground stays at that
    /// place in the world until the clip lifts it; one left too far behind steps after the body. The leg follows with a
    /// two-bone reach in the knee's own plane. No allocation; nothing feeds back into the simulation.
    /// </summary>
    public sealed class FootPlanter
    {
        /// <summary>The toes are down this far above their rest height, and up again a little higher (metres).</summary>
        private const float Down = 0.02f, Up = 0.03f;

        /// <summary>A foot this far (metres, degrees) from where the clip has it takes a step: standing, and while moving.</summary>
        private const float StandReach = 0.16f, MoveReach = 0.38f, TurnReach = 38f;

        private const float StepSeconds = 0.2f, StepHeight = 0.05f, ReleaseRate = 14f, TeleportDistance = 1.5f;

        private struct Leg
        {
            public Transform Hip, Knee, Ankle, Toe;
            public Vector3 ClipToe, ClipAnkle; // where the clip has them, before the hips are moved
            public Quaternion ClipFoot;
            public float RestHeight;
            public bool Planted;
            public float Step; // seconds left of a step
            public Vector3 Place; // the toes, world
            public float Facing; // the body's yaw when the foot was put down
            public Vector3 Offset; // from the clip's toes to the shown ones
            public float Turn; // the same for the foot's yaw
            public Vector3 StepFrom;
            public float StepTurn;
            public bool Moves; // this frame the leg has to leave the clip's pose
            public Vector3 AnklePlace; // and where its ankle and foot go
            public Quaternion Foot;
        }

        private readonly Transform _root;
        private readonly Leg[] _legs = new Leg[2];
        private readonly Transform _hips;
        private Vector3 _lastRoot;
        private Vector3 _hipShift;
        private float _hipYaw, _hipPitch;
        private Vector2 _rise;
        private float _sink, _hipDrop;
        private Quaternion _tilt = Quaternion.identity;

        /// <summary>Metres the left foot stands away from where the clip has it, the body's space: it steps there, and back.</summary>
        public Vector3 LeftStep { private get; set; }

        public bool Valid { get; }

        /// <summary>Reads the bones while the model still stands in its rest pose.</summary>
        public FootPlanter(Animator animator)
        {
            _root = animator.transform;
            _hips = animator.GetBoneTransform(HumanBodyBones.Hips);
            Valid = _hips != null;
            for (var i = 0; i < 2; i++)
            {
                var left = i == 0;
                var leg = new Leg
                {
                    Hip = animator.GetBoneTransform(left ? HumanBodyBones.LeftUpperLeg : HumanBodyBones.RightUpperLeg),
                    Knee = animator.GetBoneTransform(left ? HumanBodyBones.LeftLowerLeg : HumanBodyBones.RightLowerLeg),
                    Ankle = animator.GetBoneTransform(left ? HumanBodyBones.LeftFoot : HumanBodyBones.RightFoot),
                    Toe = animator.GetBoneTransform(left ? HumanBodyBones.LeftToes : HumanBodyBones.RightToes),
                };
                Valid &= leg.Hip != null && leg.Knee != null && leg.Ankle != null && leg.Toe != null;
                leg.RestHeight = Valid ? leg.Toe.position.y - _root.position.y : 0f;
                _legs[i] = leg;
            }
        }

        /// <summary>
        /// Before <see cref="Update"/>: moves the hips (metres, the body's space), turns them and tips them forward (degrees), with all that hangs on them
        /// but the feet. Only on the ground.
        /// </summary>
        public void MoveHips(Vector3 shift, float yaw, float pitch)
        {
            _hipShift = shift;
            _hipYaw = yaw;
            _hipPitch = pitch;
        }

        /// <summary>
        /// Before <see cref="Update"/>: the ground is a hill that rises by <paramref name="rise"/> metres a metre along the world's
        /// X and Z, <paramref name="sink"/> metres under the body, and the hips sink <paramref name="hipDrop"/> metres over it. The clips
        /// are made for level ground. Also in the air: the caller lets the hill fade there, so a jump begins without a jerk.
        /// </summary>
        public void Stand(Vector2 rise, float sink, float hipDrop = 0f)
        {
            _hipDrop = hipDrop;
            _rise = rise;
            _sink = sink;
            _tilt = rise == Vector2.zero ? Quaternion.identity : Quaternion.FromToRotation(Vector3.up, new Vector3(-rise.x, 1f, -rise.y));
        }

        /// <summary>The left foot is further off the ground in the clip than the right one.</summary>
        public bool LeftIsUp => _legs[0].ClipToe.y > _legs[1].ClipToe.y;

        /// <summary>One frame, after the Animator wrote the pose and the body was placed.</summary>
        /// <param name="grounded">False in the air and while vaulting: the feet go back to the clip.</param>
        public void Update(bool grounded, float speed, float dt)
        {
            if (!Valid)
            {
                return;
            }

            var root = _root.position;
            var jumped = (root - _lastRoot).sqrMagnitude > TeleportDistance * TeleportDistance;
            _lastRoot = root;
            if (jumped)
            {
                Reset();
            }

            var yaw = _root.eulerAngles.y;
            var reach = Mathf.Lerp(StandReach, MoveReach, speed / 2f);
            for (var i = 0; i < 2; i++)
            {
                _legs[i].ClipToe = _legs[i].Toe.position;
                _legs[i].ClipAnkle = _legs[i].Ankle.position;
                _legs[i].ClipFoot = _legs[i].Ankle.rotation;
            }

            if (grounded)
            {
                var step = _root.rotation * LeftStep;
                _legs[0].ClipToe += step;
                _legs[0].ClipAnkle += step;
            }

            // When both have to step, the right foot goes first in a turn to the left and the left one in a turn to the right:
            // the other way round they meet, because the clip's stance has the left foot in front.
            var first = Mathf.DeltaAngle(yaw, _legs[0].Facing) > 0f ? 1 : 0;
            Place(ref _legs[first], _legs[1 - first].Step > 0f, grounded, yaw, root, reach, dt);
            Place(ref _legs[1 - first], _legs[first].Step > 0f, grounded, yaw, root, reach, dt);
            var stance = grounded && (LeftStep != Vector3.zero || _hipShift.sqrMagnitude > 1e-8f || Mathf.Abs(_hipYaw) > 0.01f || _hipPitch > 0.01f);
            var moved = stance || _hipDrop > 1e-4f;
            if (moved)
            {
                _hips.position += Vector3.down * _hipDrop;
            }

            if (stance)
            {
                _hips.SetPositionAndRotation(_hips.position + _root.rotation * _hipShift,
                    Quaternion.AngleAxis(_hipYaw, _root.up) * Quaternion.AngleAxis(_hipPitch, _root.right) * _hips.rotation);
            }

            for (var i = 0; i < 2; i++)
            {
                if (moved || _legs[i].Moves)
                {
                    Reach(_legs[i], _legs[i].AnklePlace);
                    _legs[i].Ankle.rotation = _legs[i].Foot;
                }
            }
        }

        public void Reset()
        {
            for (var i = 0; i < 2; i++)
            {
                _legs[i].Planted = false;
                _legs[i].Step = 0f;
                _legs[i].Offset = Vector3.zero;
                _legs[i].Turn = 0f;
            }
        }

        private void Place(ref Leg leg, bool otherSteps, bool grounded, float yaw, Vector3 root, float reach, float dt)
        {
            var toe = leg.ClipToe;
            var height = toe.y - root.y - leg.RestHeight;
            var lift = 0f;
            if (!grounded || height > (leg.Planted ? Up : Down))
            {
                leg.Planted = false;
            }
            else if (!leg.Planted && leg.Step <= StepSeconds * 0.3f)
            {
                leg.Planted = true; // also at the end of a step: the clip is already down
                leg.Step = 0f;
                leg.Place = toe + leg.Offset;
                leg.Facing = yaw + leg.Turn;
            }

            if (leg.Step > 0f)
            {
                leg.Step -= dt;
                var t = Mathf.Clamp01(1f - leg.Step / StepSeconds);
                var left = 1f - Mathf.SmoothStep(0f, 1f, t);
                leg.Offset = leg.StepFrom * left;
                leg.Turn = leg.StepTurn * left;
                lift = StepHeight * 4f * t * (1f - t);
            }
            else if (leg.Planted)
            {
                leg.Offset = leg.Place - toe;
                leg.Offset.y = 0f;
                leg.Turn = Mathf.DeltaAngle(yaw, leg.Facing);
                if (!otherSteps && (leg.Offset.sqrMagnitude > reach * reach || Mathf.Abs(leg.Turn) > TurnReach))
                {
                    leg.Planted = false;
                    leg.Step = StepSeconds;
                    leg.StepFrom = leg.Offset;
                    leg.StepTurn = leg.Turn;
                }
            }
            else
            {
                var keep = Mathf.Exp(-ReleaseRate * dt);
                leg.Offset *= keep;
                leg.Turn *= keep;
            }

            if (grounded && height < 0f)
            {
                lift -= height; // a blend of two clips can put a foot into the ground
            }

            leg.Moves = leg.Offset.sqrMagnitude >= 1e-8f || Mathf.Abs(leg.Turn) >= 0.01f || lift > 0f || _rise != Vector2.zero;

            // The foot turns about the toes, then the ankle goes where that leaves it.
            var turn = Quaternion.AngleAxis(leg.Turn, Vector3.up);
            var at = toe + leg.Offset;
            lift += (at.x - root.x) * _rise.x + (at.z - root.z) * _rise.y - _sink;
            turn = _tilt * turn;
            leg.Foot = turn * leg.ClipFoot;
            leg.AnklePlace = at + Vector3.up * lift + turn * (leg.ClipAnkle - toe);
        }

        /// <summary>Bends the knee in its own plane until hip and ankle are as far apart as needed, then swings the leg there.</summary>
        private static void Reach(in Leg leg, Vector3 target)
        {
            Vector3 hip = leg.Hip.position, knee = leg.Knee.position, ankle = leg.Ankle.position;
            float upper = Vector3.Distance(hip, knee), lower = Vector3.Distance(knee, ankle);
            var distance = Mathf.Clamp(Vector3.Distance(hip, target), Mathf.Abs(upper - lower) + 0.02f, (upper + lower) * 0.999f);
            var axis = Vector3.Cross(knee - hip, ankle - knee);
            if (axis.sqrMagnitude < 1e-8f)
            {
                axis = -leg.Hip.right; // a dead straight leg bends forward
            }

            var now = Vector3.Angle(hip - knee, ankle - knee);
            var wanted = Mathf.Acos(Mathf.Clamp((upper * upper + lower * lower - distance * distance) / (2f * upper * lower), -1f, 1f)) * Mathf.Rad2Deg;
            leg.Knee.rotation = Quaternion.AngleAxis(now - wanted, axis) * leg.Knee.rotation;
            leg.Hip.rotation = Quaternion.FromToRotation(leg.Ankle.position - hip, target - hip) * leg.Hip.rotation;
        }
    }
}
