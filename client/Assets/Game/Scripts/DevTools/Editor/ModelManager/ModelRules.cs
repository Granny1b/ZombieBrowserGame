using System;
using System.Collections.Generic;
using System.Linq;
using Game.DevTools.Editor;
using Game.Zombies;
using UnityEngine;

namespace Game.DevTools.ModelManager
{
    /// <summary>
    /// Which model can stand where (ADR 030 M3): why one cannot be used, in plain words, and what is not good about one that
    /// can. The game's own checks decide; this only says it before the choice instead of in the game.
    /// </summary>
    public static class ModelRules
    {
        public const string HelmetChild = "Armor_Helmet";

        /// <summary>The parts of a shop window the game switches between.</summary>
        private static readonly string[] GlassParts = { "Intact", "Broken", "Scatter" };

        /// <summary>
        /// What a browser can take, per model: triangles and pieces to draw. About twice what the game's own models have
        /// (measured 2026-12-22), and only a little more for what is on the screen many times.
        /// </summary>
        public static (int Triangles, int Pieces) Budget(ModelNeed need) => need switch
        {
            ModelNeed.Weapon => (6000, 6),
            ModelNeed.Player => (8000, 10),
            ModelNeed.Zombie => (8000, 3),
            ModelNeed.Soldier => (9000, 10),
            ModelNeed.Person => (8000, 10),
            ModelNeed.Prop => (5000, 6),
            ModelNeed.Glass => (1000, 8),
            ModelNeed.Shatter => (1000, 8),
            _ => (5000, 8),
        };

        /// <summary>A picture larger than this makes the page load noticeably longer.</summary>
        public const int LargePicture = 2048;

        /// <summary>Why this prefab cannot be used here, or null when it can.</summary>
        public static string WhyNot(ModelNeed need, GameObject prefab)
        {
            if (prefab == null)
            {
                return "This model is not on this computer.";
            }

            switch (need)
            {
                case ModelNeed.LookOnly:
                    return "This one cannot be switched here.";

                case ModelNeed.Icon:
                    return "An icon is a picture, not a model.";

                case ModelNeed.Weapon:
                    var parts = WeaponModelSetup.GuessParts(prefab);
                    return LocalWeaponSetup.ShapeProblems(prefab, parts.Slide, parts.Bolt, parts.Magazine).FirstOrDefault();

                case ModelNeed.Player:
                case ModelNeed.Person:
                    return WhyNoPerson(prefab);

                case ModelNeed.Zombie:
                case ModelNeed.Soldier:
                    if (!prefab.TryGetComponent<ModularZombie>(out var zombie))
                    {
                        return "It is not made as a zombie: its arms, legs and head cannot come off.";
                    }

                    if (!zombie.Ready)
                    {
                        return "Some of its body parts are missing.";
                    }

                    return need == ModelNeed.Soldier && !HasChild(prefab, HelmetChild)
                        ? "This zombie type wears a helmet that can be shot off, and this model has none."
                        : null;

                case ModelNeed.Prop:
                    return ModelFacts.Shown(prefab).Any(r => ModelFacts.MeshOf(r) != null) ? null : "It has nothing to show.";

                case ModelNeed.Glass:
                    var missing = GlassParts.Where(p => prefab.transform.Find(p) == null).ToList();
                    return missing.Count == 0 ? null : "It cannot break: a shop window needs a whole pane, a broken one and pieces.";

                case ModelNeed.Shatter:
                    return prefab.GetComponentInChildren<Animation>(true) != null || prefab.GetComponentInChildren<ParticleSystem>(true) != null
                        ? null
                        : "Nothing in it moves, so no glass would fly.";

                case ModelNeed.Blood:
                    var systems = prefab.GetComponentsInChildren<ParticleSystem>(true);
                    return systems.Length == 0 ? "It is not an effect: nothing in it moves."
                        : systems.Any(s => s.main.loop) ? "It never ends. A hit needs an effect that stops by itself."
                        : systems.Any(s => s.main.stopAction == ParticleSystemStopAction.Destroy) ? "It deletes itself, but the game uses each effect again and again."
                        : null;

                case ModelNeed.Stain:
                    var flat = prefab.GetComponentsInChildren<MeshRenderer>(true).Where(r => ModelFacts.MeshOf(r) != null).ToList();
                    return flat.Count != 1 ? "A stain is one flat picture on the ground."
                        : Flatness(ModelFacts.Of(prefab).Size) > 0.05f ? "It is not flat, so it cannot lie on the ground as a stain." : null;

                default:
                    throw new ArgumentOutOfRangeException(nameof(need), need, null);
            }
        }

        private static string WhyNoPerson(GameObject prefab)
        {
            var animator = prefab.GetComponentInChildren<Animator>(true);
            if (animator == null || animator.avatar == null)
            {
                return "It has no skeleton that can be moved.";
            }

            if (!animator.avatar.isValid || !animator.avatar.isHuman)
            {
                return "Its skeleton is not a person's, so our movements do not fit it.";
            }

            return ModelFacts.Shown(prefab).OfType<SkinnedMeshRenderer>().Any(s => s.sharedMesh != null) ? null : "It has no body to show.";
        }

        private static float Flatness(Vector3 size) => Mathf.Min(size.x, size.y, size.z) / Mathf.Max(0.001f, Mathf.Max(size.x, size.y, size.z));

        private static bool HasChild(GameObject prefab, string name) => prefab.GetComponentsInChildren<Transform>(true).Any(t => t.name == name);

        /// <summary>What the owner should know about a model that can be used: too heavy for the browser, too large, pink.</summary>
        /// <param name="known">The pictures the rest of the game loads anyway: most models of one pack share one large picture.</param>
        public static List<string> Warnings(ModelNeed need, ModelFacts facts, float scale = 1f, ICollection<Texture> known = null)
        {
            var warnings = new List<string>();
            if (need == ModelNeed.Icon || need == ModelNeed.LookOnly)
            {
                return warnings;
            }

            if (facts.HasBrokenMaterial)
            {
                warnings.Add("A part of it would be pink: a material is missing.");
            }

            var (triangles, pieces) = Budget(need);
            if (facts.Triangles > triangles)
            {
                warnings.Add($"Heavy for the browser: {facts.Triangles:N0} triangles, {triangles:N0} is a good limit here.");
            }

            if (facts.Pieces > pieces)
            {
                warnings.Add($"Slow for the browser: it is drawn in {facts.Pieces} pieces, {pieces} is a good limit here.");
            }

            var picture = facts.LargestPicture(known);
            if (picture > LargePicture)
            {
                warnings.Add($"The page loads longer: it brings a picture of {picture} pixels that nothing else in the game uses.");
            }

            var tall = facts.Size.y * scale;
            if ((need == ModelNeed.Player || need == ModelNeed.Person || need == ModelNeed.Zombie || need == ModelNeed.Soldier) && facts.Size.y > 0f &&
                (tall < 1.55f || tall > 2.15f))
            {
                warnings.Add(need == ModelNeed.Person
                    ? $"It is {tall:0.00} m tall. A person is about 1.80 m."
                    : $"It is {tall:0.00} m tall, but hits count for a body of about 1.80 m: shots would seem to miss or to hit the air.");
            }

            return warnings;
        }
    }
}
