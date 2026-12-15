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
            public float RestHeight;
            public bool Planted;
            public float Step; // seconds left of a step
            public Vector3 Place; // the toes, world
            public float Facing; // the body's yaw when the foot was put down
            public Vector3 Offset; // from the clip's toes to the shown ones
            public float Turn; // the same for the foot's yaw
            public Vector3 StepFrom;
            public float StepTurn;
        }

        private readonly Transform _root;
        private readonly Leg[] _legs = new Leg[2];
        private Vector3 _lastRoot;

        public bool Valid { get; }

        /// <summary>Reads the bones while the model still stands in its rest pose.</summary>
        public FootPlanter(Animator animator)
        {
            _root = animator.transform;
            Valid = true;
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
            Place(ref _legs[0], _legs[1].Step > 0f, grounded, yaw, root.y, reach, dt);
            Place(ref _legs[1], _legs[0].Step > 0f, grounded, yaw, root.y, reach, dt);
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

        private static void Place(ref Leg leg, bool otherSteps, bool grounded, float yaw, float ground, float reach, float dt)
        {
            var toe = leg.Toe.position;
            var height = toe.y - ground - leg.RestHeight;
            var lift = 0f;
            if (!grounded || height > (leg.Planted ? Up : Down))
            {
                leg.Planted = false;
            }
            else if (!leg.Planted && leg.Step <= 0f)
            {
                leg.Planted = true;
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

            if (leg.Offset.sqrMagnitude < 1e-8f && Mathf.Abs(leg.Turn) < 0.01f && lift <= 0f)
            {
                return;
            }

            // The foot turns about the toes, then the ankle goes where that leaves it.
            var turn = Quaternion.AngleAxis(leg.Turn, Vector3.up);
            var foot = turn * leg.Ankle.rotation;
            var ankle = toe + leg.Offset + Vector3.up * lift + turn * (leg.Ankle.position - toe);
            Reach(leg, ankle);
            leg.Ankle.rotation = foot;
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
