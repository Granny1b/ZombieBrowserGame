using Game.DevTools.Editor;
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Game.DevTools.AnimationReview
{
    /// <summary>The eight categories of the quality standard, 0-100 each. -1 = not judged.</summary>
    [Serializable]
    public struct AnimationScore
    {
        public float Hands, Anatomy, Stability, Posture, Timing, Clipping, Gameplay, Technical;

        public static readonly float[] Weights = { 25f, 20f, 15f, 10f, 10f, 10f, 5f, 5f };
        public static readonly string[] Names = { "hands", "anatomy", "stability", "posture", "timing", "clipping", "gameplay", "technical" };

        public float[] All => new[] { Hands, Anatomy, Stability, Posture, Timing, Clipping, Gameplay, Technical };

        public static AnimationScore From(float[] v) => new AnimationScore
        {
            Hands = v[0], Anatomy = v[1], Stability = v[2], Posture = v[3], Timing = v[4], Clipping = v[5], Gameplay = v[6], Technical = v[7],
        };

        /// <summary>
        /// What the numbers alone give. At a limit a category has 90, at zero error 100, past it 10 fewer per 10% over. Posture
        /// and the gameplay look cannot be measured here: -1 until somebody looked at the pictures.
        /// </summary>
        public static AnimationScore Measured(AnimationResult r)
        {
            float Part(float value, float limit) => value <= limit ? 100f - 10f * value / limit : Mathf.Max(0f, 90f - 100f * (value - limit) / limit);
            float Least(params float[] v) => Mathf.Min(v);
            return new AnimationScore
            {
                Hands = Least(100f - 2f * (100f - Mathf.Min(r.RightFingerPercent, r.LeftFingerPercent)), Part(r.HandPenetrationMm, AnimationLimits.HandPenetrationMm),
                    Part(Mathf.Max(r.RightHandDegrees, r.LeftHandDegrees), AnimationLimits.HandDegrees)),
                Anatomy = Mathf.Max(0f, r.JointOkPercent - (r.JointOkPercent < 100f ? 11f : 0f) - 10f * r.ElbowFlips),
                Stability = Least(Part(r.RightHandMm, AnimationLimits.PrimaryHandMm), Part(r.LeftHandMm, AnimationLimits.SecondaryHandMm),
                    Part(r.RightDriftMm, AnimationLimits.DriftMm), Part(r.LeftDriftMm, AnimationLimits.DriftMm)),
                Posture = -1f,
                Timing = Mathf.Max(0f, 100f - 11f * r.Snaps),
                Clipping = Part(r.BodyPenetrationMm, AnimationLimits.BodyPenetrationMm),
                Gameplay = -1f,
                Technical = Mathf.Max(0f, Least(Part(r.FootSlideMm, AnimationLimits.FootSlideMm), Part(r.LoopMm, AnimationLimits.LoopMm),
                    Part(r.LoopDegrees, AnimationLimits.LoopDegrees)) - 50f * r.Errors),
            };
        }

        /// <summary>The lower of two judgements per category, so neither numbers nor eyes can excuse the other.</summary>
        public static AnimationScore Strictest(in AnimationScore a, in AnimationScore b)
        {
            float[] x = a.All, y = b.All;
            for (var i = 0; i < x.Length; i++)
            {
                x[i] = x[i] < 0f ? y[i] : y[i] < 0f ? x[i] : Mathf.Min(x[i], y[i]);
            }

            return From(x);
        }

        /// <summary>The weighted total, or -1 while a category is not judged.</summary>
        public float Total
        {
            get
            {
                var total = 0f;
                var v = All;
                for (var i = 0; i < v.Length; i++)
                {
                    if (v[i] < 0f)
                    {
                        return -1f;
                    }

                    total += v[i] * Weights[i] / 100f;
                }

                return total;
            }
        }
    }

    /// <summary>
    /// Merges a review's measurements with the judgements of its pictures into the status register
    /// <c>Documentation/Animation/animation_quality_results.json</c>. Batch:
    /// <c>AnimationRegister.RunFromCommandLine -reviewOut AnimationReview/final -reviewBaseline AnimationReview/baseline
    /// -reviewVisual visual.json -reviewVersion "v7"</c>.
    /// </summary>
    public static class AnimationRegister
    {
        public const string Output = "../Documentation/Animation/animation_quality_results.json";

        [Serializable]
        public sealed class Judgement
        {
            public string Weapon, Animation;
            public float Hands = -1f, Anatomy = -1f, Stability = -1f, Posture = -1f, Timing = -1f, Clipping = -1f, Gameplay = -1f, Technical = -1f;
            public string Reason;

            /// <summary>Open defects somebody saw, "critical: ...", "major: ..." or "minor: ...".</summary>
            public string[] Defects = Array.Empty<string>();
        }

        [Serializable]
        private sealed class Judgements
        {
            public Judgement[] Results = Array.Empty<Judgement>();
        }

        [Serializable]
        public sealed class Row
        {
            public string Animation, Weapon, Category, Version, Status;
            public float InitialMeasuredScore, CurrentScore;
            public AnimationScore Measured, Visual, Scores;
            public int Iterations;
            public string[] FailedCriteria;
            public string[] RemainingDefects;
            public string VisualReason;
            public string Evidence;
        }

        [Serializable]
        private sealed class Register
        {
            public string Written, Unity, Standard;
            public int Passed, Total;
            public Row[] Animations;
        }

        public static void RunFromCommandLine()
        {
            string current = "AnimationReview/final", before = "AnimationReview/baseline", visual = string.Empty, version = string.Empty;
            var iterations = 0;
            var args = Environment.GetCommandLineArgs();
            for (var i = 0; i + 1 < args.Length; i++)
            {
                switch (args[i])
                {
                    case "-reviewOut": current = args[i + 1]; break;
                    case "-reviewBaseline": before = args[i + 1]; break;
                    case "-reviewVisual": visual = args[i + 1]; break;
                    case "-reviewVersion": version = args[i + 1]; break;
                    case "-reviewIterations": iterations = int.Parse(args[i + 1]); break;
                }
            }

            Write(current, before, visual, version, iterations);
        }

        private static void Write(string current, string before, string visual, string version, int iterations)
        {
            var now = JsonUtility.FromJson<AnimationReview.Report>(File.ReadAllText(current + "/measurements.json"));
            var old = JsonUtility.FromJson<AnimationReview.Report>(File.ReadAllText(before + "/measurements.json"));
            var seen = visual.Length > 0 ? JsonUtility.FromJson<Judgements>(File.ReadAllText(visual)) : new Judgements();
            var rows = new List<Row>();
            var passed = 0;
            foreach (var r in now.Results)
            {
                var first = Array.Find(old.Results, x => x.Weapon == r.Weapon && x.Animation == r.Animation);
                var j = Array.Find(seen.Results, x => x.Weapon == r.Weapon && x.Animation == r.Animation);
                var measured = AnimationScore.Measured(r);
                var judged = j == null ? AnimationScore.From(new[] { -1f, -1f, -1f, -1f, -1f, -1f, -1f, -1f })
                    : AnimationScore.From(new[] { j.Hands, j.Anatomy, j.Stability, j.Posture, j.Timing, j.Clipping, j.Gameplay, j.Technical });
                var scores = AnimationScore.Strictest(measured, judged);
                var serious = j != null && Array.Exists(j.Defects, d => !d.StartsWith("minor"));
                var accepted = r.Failed.Length == 0 && j != null && !serious && scores.Total >= 95f && Array.TrueForAll(scores.All, s => s >= 90f);
                passed += accepted ? 1 : 0;
                rows.Add(new Row
                {
                    Animation = r.Animation, Weapon = r.Weapon, Category = r.Category, Version = version,
                    Status = accepted ? "PASSED" : j == null ? "VALIDATING" : "IMPROVING",
                    InitialMeasuredScore = first != null ? MeasuredTotal(AnimationScore.Measured(first)) : -1f, CurrentScore = scores.Total,
                    Measured = measured, Visual = judged, Scores = scores, Iterations = iterations, FailedCriteria = r.Failed,
                    RemainingDefects = j != null ? j.Defects : Array.Empty<string>(), VisualReason = j != null ? j.Reason : "not looked at yet",
                    Evidence = $"client/{current}/{r.Weapon.Replace("weapon.", string.Empty)}__{r.Animation}__*.jpg (local only: shows paid art)",
                });
            }

            Directory.CreateDirectory(Path.GetDirectoryName(Output) ?? ".");
            File.WriteAllText(Output, JsonUtility.ToJson(new Register
            {
                Written = DateTime.UtcNow.ToString("yyyy-MM-dd"), Unity = now.Unity, Standard = "ANIMATION_QUALITY_STANDARD.md", Passed = passed,
                Total = rows.Count, Animations = rows.ToArray(),
            }, true).Replace("\r\n", "\n") + "\n");
            Debug.Log($"[Animation Review] register: {passed} of {rows.Count} PASSED");
        }

        /// <summary>The measured categories only, scaled to 100: the baseline was never judged by eye in every category.</summary>
        private static float MeasuredTotal(in AnimationScore s)
        {
            float total = 0f, weight = 0f;
            var v = s.All;
            for (var i = 0; i < v.Length; i++)
            {
                if (v[i] >= 0f)
                {
                    total += v[i] * AnimationScore.Weights[i];
                    weight += AnimationScore.Weights[i];
                }
            }

            return total / weight;
        }
    }
}
