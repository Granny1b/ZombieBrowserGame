using System;
using System.Collections.Generic;
using Game.Net;
using UnityEngine;

namespace Game.DevTools.AnimationReview
{
    /// <summary>
    /// The legs (ADR 046 K8): slow steps in every direction, standing and crouched, hills, stops, landings and turns on the spot.
    /// Only reviewed by name: <c>-reviewStates legs</c> takes all of them, <c>legs_turn</c> all turns.
    /// </summary>
    public sealed partial class ReviewScenario
    {
        /// <summary>The ground rises by this many degrees along +Z.</summary>
        public float Slope;

        public static List<ReviewScenario> Legs()
        {
            var list = new List<ReviewScenario>();
            ReviewScenario Add(string name, float seconds, Func<float, ReviewMoment> at, float[] keys = null)
            {
                var s = new ReviewScenario { Name = "legs_" + name, Seconds = seconds, At = at, Moves = true };
                s.Keys = keys ?? s.Keys;
                list.Add(s);
                return s;
            }

            float walk = Motor.WalkSpeed, run = Motor.RunSpeed, sprint = Motor.SprintSpeed, crouch = Motor.CrouchSpeed;
            var aimed = Motor.AimSpeedMultiplier;
            foreach (var low in new[] { false, true })
            {
                var pace = (low ? Mathf.Min(walk, crouch) : walk) * aimed; // the Walk key and aiming
                var stance = low ? "crouch" : "stand";
                for (var degrees = 0; degrees < 360; degrees += 45)
                {
                    var way = Way(degrees, pace);
                    Add($"{stance}_{degrees:000}", 2.4f, t => Aim(Body(way.x, way.y, low)));
                }

                foreach (var degrees in new[] { 22, 68, 112, 158 }) // between two clips
                {
                    var way = Way(degrees, pace);
                    Add($"{stance}_{degrees:000}", 2.4f, t => Aim(Body(way.x, way.y, low)));
                }

                Add($"{stance}_circle", 6f, t =>
                {
                    var way = Way(Mathf.Max(0f, t) * 60f, pace);
                    return Aim(Body(way.x, way.y, low));
                });
                foreach (var slope in new[] { 8, 15, 25 })
                {
                    Add($"{stance}_up{slope}", 2.4f, t => Aim(Body(0f, pace, low))).Slope = slope;
                    Add($"{stance}_down{slope}", 2.4f, t => Aim(Body(0f, pace, low))).Slope = -slope;
                }

                Add($"{stance}_across15", 2.4f, t => Aim(Body(pace * Motor.BackStrafeMultiplier, 0f, low))).Slope = 15f;
                Add($"{stance}_on15", 1f, t => Body(0f, 0f, low)).Slope = 15f;
            }

            Add("side_free", 2.4f, t => Body(-walk * Motor.BackStrafeMultiplier, 0f)); // not aiming: a pistol leaves the left arm to the clip
            Add("walk", 2.4f, t => Body(0f, walk));
            Add("walk_up15", 2.4f, t => Body(0f, walk)).Slope = 15f;
            Add("run", 2f, t => Body(0f, run));
            Add("run_up15", 2f, t => Body(0f, run)).Slope = 15f;
            Add("run_down15", 2f, t => Body(0f, run)).Slope = -15f;
            Add("sprint", 2f, t => Sprint(sprint));
            Add("crouch_walk", 2.4f, t => Body(0f, crouch, true));

            var stopped = new[] { 0.15f, 0.22f, 0.28f, 0.36f, 0.5f, 0.75f };
            Add("stop_walk", 1.4f, t => t < 0.3f ? Body(0f, walk) : Body(), stopped);
            Add("stop_aim", 1.4f, t => Aim(t < 0.3f ? Body(0f, walk * aimed) : Body()), stopped);
            Add("stop_run", 1.4f, t => t < 0.3f ? Body(0f, run) : Body(), stopped);
            Add("stop_side", 1.4f, t => t < 0.3f ? Body(run * Motor.BackStrafeMultiplier, 0f) : Body(), stopped);
            Add("stop_sprint", 1.4f, t => t < 0.3f ? Sprint(sprint) : Body(), stopped);
            Add("stop_sprint_late", 1.4f, t => t < 0.45f ? Sprint(sprint) : Body(), stopped);
            Add("stop_sprint_crouch", 1.4f, t => t < 0.3f ? Sprint(sprint) : Body(crouch: true), stopped);
            Add("stop_sprint_go", 1.4f, t => t < 0.3f || t > 0.5f ? Sprint(sprint) : Body(), stopped);
            Add("start_run", 1.4f, t => t < 0.3f ? Body() : Body(0f, run), stopped);
            Add("reverse_side", 1.4f, t => Body((t < 0.3f ? 1f : -1f) * run * Motor.BackStrafeMultiplier, 0f), stopped);

            var landed = new[] { 0.1f, 0.38f, 0.45f, 0.52f, 0.62f, 0.8f };
            Add("land_jump", 1.4f, t => Fall(Body(), t, Motor.JumpSpeed, 0f), landed);
            Add("land_jump_run", 1.4f, t => Fall(Body(0f, run), t, Motor.JumpSpeed, 0f), landed);
            Add("land_jump_crouch", 1.4f, t => Fall(Body(crouch: true), t, Motor.JumpSpeed, 0f), landed);
            Add("land_high", 1.4f, t => Fall(Body(), t, 0f, 3f), landed);
            Add("land_high_run", 1.4f, t => Fall(Body(0f, run), t, 0f, 3f), landed);
            Add("land_high_go", 1.4f, t => Fall(t < 0.8f ? Body() : Body(0f, run), t, 0f, 3f), landed);

            var turned = new[] { 0.08f, 0.16f, 0.22f, 0.3f, 0.4f, 0.6f };
            foreach (var degrees in new[] { 45, 90, 135, 180 })
            {
                foreach (var side in new[] { -1, 1 })
                {
                    var name = $"{(side < 0 ? "left" : "right")}{degrees}";
                    Add("turn_fast_" + name, 1.6f, t => Turned(Body(), side * degrees * Mathf.SmoothStep(0f, 1f, (t - 0.1f) / 0.2f)), turned);
                    Add("turn_slow_" + name, 1.6f, t => Turned(Body(), side * degrees * Mathf.SmoothStep(0f, 1f, (t - 0.1f) / 0.9f)), turned);
                }
            }

            Add("turn_crouch_right135", 1.6f, t => Turned(Body(crouch: true), 135f * Mathf.SmoothStep(0f, 1f, (t - 0.1f) / 0.3f)), turned);
            Add("turn_crouch_left135", 1.6f, t => Turned(Body(crouch: true), -135f * Mathf.SmoothStep(0f, 1f, (t - 0.1f) / 0.3f)), turned);
            Add("turn_back_again", 1.6f, t => Turned(Body(), 120f * (Mathf.SmoothStep(0f, 1f, (t - 0.1f) / 0.2f) - Mathf.SmoothStep(0f, 1f, (t - 0.4f) / 0.2f))), turned);
            Add("turn_round", 3f, t => Turned(Body(), 180f * Mathf.Max(0f, t)));
            return list;
        }

        private static Vector2 Way(float degrees, float pace)
        {
            var way = new Vector2(Mathf.Sin(degrees * Mathf.Deg2Rad), Mathf.Cos(degrees * Mathf.Deg2Rad));
            return way * (pace * Mathf.Lerp(Motor.BackStrafeMultiplier, 1f, Mathf.Clamp01(way.y))); // PlayerMotorSimulation.GaitSpeed
        }

        private static ReviewMoment Turned(ReviewMoment m, float yaw)
        {
            m.Body.Yaw = yaw;
            return m;
        }

        /// <summary>Leaves the ground at 0.1 s, <paramref name="up"/> m/s from <paramref name="height"/> metres, and falls until it is down.</summary>
        private static ReviewMoment Fall(ReviewMoment m, float t, float up, float height)
        {
            t -= 0.1f;
            m.Height = t < 0f ? height : Mathf.Max(0f, height + up * t + 0.5f * Motor.Gravity * t * t);
            if (t >= 0f && m.Height > 0f)
            {
                m.Body.Grounded = false;
                m.Body.Velocity.y = up + Motor.Gravity * t;
            }

            return m;
        }
    }
}
