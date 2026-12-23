using System.Collections.Generic;

namespace Game.Zombies
{
    /// <summary>What the plan decided for one body in this frame.</summary>
    public struct ZombieDraw
    {
        /// <summary>Metres from the camera, as near as its zoom makes it look (<see cref="Game.Core.CameraZoom"/>).</summary>
        public float Distance;

        /// <summary>Skinned and animated in every frame. The others are drawn as a baked pose.</summary>
        public bool FullMotion;

        /// <summary>A body drawn as a baked pose takes a new one now.</summary>
        public bool Pose;
        public bool Shadow;

        /// <summary>The mesh level, 0 = the original. A baked body changes to it with its next pose.</summary>
        public int Detail;
    }

    /// <summary>
    /// Decides each frame which bodies move in full, cast a shadow, get a new baked pose, and how fine their mesh is
    /// (ADR 026). Only numbers, no scene. Every limit has some slack, so two bodies at the same distance do not take turns,
    /// and what costs a bake or a skinning start is spread over frames.
    /// </summary>
    public sealed class ZombieDrawPlan
    {
        /// <summary>One zombie from the moment it is drawn until it leaves.</summary>
        public sealed class Body
        {
            // Set by the caller every frame.
            /// <summary>Metres from the camera, as near as its zoom makes it look.</summary>
            public float Distance;

            /// <summary>Distance for the choice of who moves in full and casts a shadow: farther for one that nobody can see.</summary>
            public float Rank;

            /// <summary>This player's shots hit it just now: it moves in full with its finest mesh, however far away.</summary>
            public bool Shot;

            /// <summary>For the caller: when that was, and when it last began an attack.</summary>
            public float ShotAt, AttackedAt;

            /// <summary>Depth in front of the camera as if its field of view were 50 degrees; 0 or less = behind it.</summary>
            public float Depth;

            /// <summary>0..1, different for neighbours, so that they do not all get their pose in the same frame.</summary>
            public float Beat;
            public bool Dead;

            /// <summary>Dead, and lies still.</summary>
            public bool Settled;

            /// <summary>Flat on the ground by now: lies dead, or crawls.</summary>
            public bool Low;

            /// <summary>A camera saw it in the last frame.</summary>
            public bool InView;

            public ZombieDraw Draw;

            internal bool Known;
            internal bool Wanted;
            internal bool LaidOut;
            internal bool BakedLow;
            internal int BakedDetail;
            internal float NextPose;
            internal float CoarserAt;
            internal float Urgency;

            /// <summary>Since when a body that needs no regular poses waits for one.</summary>
            internal float WaitsSince;

            /// <summary>It is another zombie now.</summary>
            public void Reset()
            {
                Draw = default;
                Known = Wanted = LaidOut = BakedLow = Dead = Settled = Low = InView = Shot = false;
                BakedDetail = 0;
                NextPose = Urgency = 0f;
                ShotAt = AttackedAt = float.NegativeInfinity;
                CoarserAt = WaitsSince = float.PositiveInfinity;
            }
        }

        private const float ShadowMargin = 2f;
        private const float FullMotionMargin = 2f;

        /// <summary>How many poses overdue it counts when a baked body shows a coarser mesh than it should.</summary>
        private const float FinerFirst = 2f;

        public void Step(List<Body> bodies, float now, ZombieLookSettings settings)
        {
            var bakes = settings.BakesPerFrame;
            ChooseDetail(bodies, now, settings);
            bakes -= ChooseFullMotion(bodies, now, settings);
            ChooseShadows(bodies, settings);
            ChoosePoses(bodies, now, settings, bakes);
            foreach (var body in bodies)
            {
                body.Known = true;
                body.Draw.Distance = body.Distance;
            }
        }

        /// <summary>Finer at once, coarser with slack and a delay. One behind the camera stays as it is.</summary>
        private static void ChooseDetail(List<Body> bodies, float now, ZombieLookSettings settings)
        {
            foreach (var body in bodies)
            {
                if (!body.Known)
                {
                    body.Draw.Detail = body.Shot ? 0 : settings.LevelAt(body.Depth > 0f ? body.Depth : body.Distance);
                    continue;
                }

                if (body.Shot)
                {
                    body.Draw.Detail = 0;
                    body.CoarserAt = float.PositiveInfinity;
                    continue;
                }

                if (body.Depth <= 0f) continue;
                var finer = settings.LevelAt(body.Depth);
                var coarser = settings.LevelAt(body.Depth, settings.DetailSlack);
                if (coarser <= body.Draw.Detail)
                {
                    body.CoarserAt = float.PositiveInfinity;
                    if (finer < body.Draw.Detail) body.Draw.Detail = finer;
                }
                else if (float.IsPositiveInfinity(body.CoarserAt))
                {
                    body.CoarserAt = now + settings.DetailDelay;
                }
                else if (now >= body.CoarserAt)
                {
                    body.Draw.Detail = coarser;
                    body.CoarserAt = float.PositiveInfinity;
                }
            }
        }

        /// <returns>How many bodies became a baked pose, which bakes them.</returns>
        private static int ChooseFullMotion(List<Body> bodies, float now, ZombieLookSettings settings)
        {
            var full = 0;
            foreach (var body in bodies)
            {
                body.Wanted = false;
                if (!body.Dead && body.Draw.FullMotion) full++;
            }

            for (var n = 0; n < settings.FullMotionCount; n++)
            {
                Body best = null;
                var least = float.PositiveInfinity;
                foreach (var body in bodies)
                {
                    if (body.Wanted || body.Dead || TooFar(body, settings)) continue;
                    var rank = body.Draw.FullMotion ? body.Rank / settings.Slack : body.Rank;
                    if (rank < least)
                    {
                        least = rank;
                        best = body;
                    }
                }

                if (best == null) break;
                best.Wanted = true;
            }

            var baked = 0;
            for (var n = 0; n < settings.SwapsPerFrame; n++)
            {
                Body worst = null;
                foreach (var body in bodies)
                {
                    if (body.Dead || body.Wanted || !body.Draw.FullMotion) continue;
                    if (worst == null || body.Rank > worst.Rank) worst = body;
                }

                if (worst == null) break;
                Freeze(worst, now, settings);
                baked++;
                full--;
            }

            for (int n = 0, swaps = 0; n < settings.FullMotionCount && full < settings.FullMotionCount; n++)
            {
                Body best = null;
                foreach (var body in bodies)
                {
                    // A new one costs as much either way, so it does not wait for its turn.
                    if (!body.Wanted || body.Draw.FullMotion || (body.Known && swaps >= settings.SwapsPerFrame)) continue;
                    if (best == null || body.Rank < best.Rank) best = body;
                }

                if (best == null) break;
                best.Draw.FullMotion = true;
                if (best.Known) swaps++;
                full++;
            }

            foreach (var body in bodies)
            {
                // The dead play their fall in full; they are few and soon lie still.
                if (body.Dead)
                {
                    var falls = !body.Settled && !TooFar(body, settings);
                    if (falls) body.Draw.FullMotion = true;
                    else if (body.Draw.FullMotion)
                    {
                        Freeze(body, now, settings);
                        baked++;
                    }
                }

                if (!body.Known && !body.Draw.FullMotion)
                {
                    Freeze(body, now, settings);
                    baked++;
                }
            }

            return baked;
        }

        private static bool TooFar(Body body, ZombieLookSettings settings) =>
            !body.Shot && body.Distance > settings.FullMotionDistance + (body.Draw.FullMotion ? FullMotionMargin : 0f);

        /// <summary>The view bakes it now, with the mesh it should have.</summary>
        private static void Freeze(Body body, float now, ZombieLookSettings settings)
        {
            body.Draw.FullMotion = false;
            Baked(body);
            body.NextPose = now + settings.PoseInterval(body.Draw.Detail) * (0.5f + 0.5f * body.Beat);
        }

        private static void Baked(Body body)
        {
            body.BakedDetail = body.Draw.Detail;
            body.LaidOut = body.Settled;
            body.BakedLow = body.Low;
            body.WaitsSince = float.PositiveInfinity;
        }

        /// <summary>How urgent a single pose is. It grows, or a corpse would wait for as long as the living want more than there is.</summary>
        private static float Once(Body body, float first, float now, ZombieLookSettings settings)
        {
            if (float.IsPositiveInfinity(body.WaitsSince)) body.WaitsSince = now;
            return first + (now - body.WaitsSince) / settings.PoseInterval(body.Draw.Detail);
        }

        private static void ChooseShadows(List<Body> bodies, ZombieLookSettings settings)
        {
            foreach (var body in bodies) body.Wanted = false;
            for (var n = 0; n < settings.ShadowCount; n++)
            {
                Body best = null;
                var least = float.PositiveInfinity;
                foreach (var body in bodies)
                {
                    if (body.Wanted || body.Distance > settings.ShadowDistance + (body.Draw.Shadow ? ShadowMargin : 0f)) continue;
                    var rank = body.Draw.Shadow ? body.Rank / settings.Slack : body.Rank;
                    if (rank < least)
                    {
                        least = rank;
                        best = body;
                    }
                }

                if (best == null) break;
                best.Wanted = true;
            }

            foreach (var body in bodies) body.Draw.Shadow = body.Wanted;
        }

        private static void ChoosePoses(List<Body> bodies, float now, ZombieLookSettings settings, int left)
        {
            foreach (var body in bodies)
            {
                body.Draw.Pose = false;
                body.Urgency = 0f;
                if (body.Draw.FullMotion) continue;
                if (body.Settled ? !body.LaidOut : !body.InView && body.Low && !body.BakedLow)
                {
                    // Also out of view: the bounds of the standing pose would hide it at the edge of the picture.
                    body.Urgency = Once(body, FinerFirst, now, settings);
                    continue;
                }

                if (!body.InView) continue;
                var finer = body.BakedDetail > body.Draw.Detail;
                if (body.Settled)
                {
                    if (body.BakedDetail != body.Draw.Detail) body.Urgency = Once(body, finer ? FinerFirst : 1f, now, settings);
                    continue;
                }

                // The living change to a coarser mesh with their next pose.
                if (now >= body.NextPose) body.Urgency = 1f + (now - body.NextPose) / settings.PoseInterval(body.Draw.Detail);
                if (finer) body.Urgency += FinerFirst;
            }

            for (; left > 0; left--)
            {
                Body best = null;
                foreach (var body in bodies)
                {
                    if (body.Urgency <= 0f || body.Draw.Pose) continue;
                    if (best == null || body.Urgency > best.Urgency || (body.Urgency == best.Urgency && body.Distance < best.Distance)) best = body;
                }

                if (best == null) return;
                var interval = settings.PoseInterval(best.Draw.Detail);
                best.Draw.Pose = true;
                Baked(best);
                best.NextPose = UnityEngine.Mathf.Max(best.NextPose + interval, now + interval * (0.5f + 0.5f * best.Beat));
            }
        }
    }
}
