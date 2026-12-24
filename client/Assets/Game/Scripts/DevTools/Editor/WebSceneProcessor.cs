using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Game.DevTools.Editor
{
    /// <summary>
    /// Makes a scene lighter for the browser while it is built (ADR 008, addition of 2026-12-24): no characters nobody sees,
    /// smaller pictures (<see cref="WebTextures"/>), lighter shapes (<see cref="WebMeshes"/>). It changes the build's copy of
    /// the scene only. The server and the Windows client get none of this. Raise the version when it does something else, or
    /// Unity may take the scene from its cache.
    /// </summary>
    [BuildCallbackVersion(1)]
    public sealed class WebSceneProcessor : IProcessSceneWithReport
    {
        /// <summary>After a map's own size pass, which takes away the shapes that were merged into others.</summary>
        public int callbackOrder => 200;

        public void OnProcessScene(Scene scene, BuildReport report)
        {
            if (report == null || report.summary.platform != BuildTarget.WebGL)
            {
                return;
            }

            var roots = scene.GetRootGameObjects();
            var (people, removed) = RemoveUnseenBodies(roots);
            Debug.Log($"[Browser build] {scene.name}: {removed} switched-off bodies and parts removed from {people} people");
            Debug.Log($"[Browser build] {scene.name}: {WebTextures.UseIn(roots)}");
            Debug.Log($"[Browser build] {scene.name}: {WebMeshes.Lighten(roots, WebMeshes.IsPlain)}");
        }

        /// <summary>
        /// The packs' characters carry all others of the pack, switched off. Here they go where nothing can switch them on: no
        /// script on, above or below the character, and no animation that does it. Returns the characters and the objects removed.
        /// </summary>
        public static (int People, int Removed) RemoveUnseenBodies(IEnumerable<GameObject> roots)
        {
            int people = 0, removed = 0;
            var bodies = roots.SelectMany(r => r.GetComponentsInChildren<SkinnedMeshRenderer>(true)).Where(b => b.transform.parent != null)
                .GroupBy(b => b.transform.parent).ToList();
            foreach (var group in bodies)
            {
                var person = group.Key;
                if (person == null || group.All(b => b.gameObject.activeSelf) || !group.Any(b => b.gameObject.activeInHierarchy) ||
                    person.GetComponentsInParent<MonoBehaviour>(true).Length > 0 || person.GetComponentsInChildren<MonoBehaviour>(true).Length > 0 ||
                    person.GetComponentsInParent<Transform>(true).Any(IsSwitchedByAnimation))
                {
                    continue;
                }

                people++;
                removed += LocalAssetRegistrySetup.RemoveUnseen(person);
            }

            return (people, removed);
        }

        private static bool IsSwitchedByAnimation(Transform t) =>
            (t.TryGetComponent<Animator>(out _) || t.TryGetComponent<Animation>(out _)) &&
            AnimationUtility.GetAnimationClips(t.gameObject).Any(clip => clip != null && AnimationUtility.GetCurveBindings(clip).Any(b => b.propertyName == "m_IsActive"));
    }
}
