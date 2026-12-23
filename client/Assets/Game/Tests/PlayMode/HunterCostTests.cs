#if UNITY_EDITOR
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using Game.Core;
using Game.Net.Combat;
using Game.Player;
using Game.Weapons;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Debug = UnityEngine.Debug;

namespace Game.Tests.PlayMode
{
    /// <summary>
    /// What 20 armed players cost a frame with the Hunter's art, with only the old art, and unseen (ADR 028). A measurement for
    /// one PC, so it is only run by name; the script part of the view is timed, not the Animator or the drawing.
    /// </summary>
    [Explicit("a measurement")]
    public sealed class HunterCostTests
    {
        private const int Players = 20, Warm = 60, Frames = 300;
        private const string Content = "Assets/Game/Content/";

        private sealed class Man
        {
            public GameObject Root;
            public PlayerAnimationDriver Driver;
            public PlayerWeaponView View;
            public CharacterVisual Visual;
        }

        private sealed class After : MonoBehaviour
        {
            public System.Action Do;

            private void LateUpdate() => Do?.Invoke();
        }

        [UnityTest]
        public IEnumerator TwentyPlayers()
        {
            var registry = AssetDatabase.LoadAssetAtPath<AssetRegistry>(Content + "AssetRegistry.asset");
            var character = AssetRegistry.Resolve(AssetRegistry.PlayerCharacterId, registry);
            if (GameInfo.IsDedicatedServer || character == null || character.Prefab == null)
            {
                Assert.Ignore("needs the local art and a client build target");
            }

            var before = WeaponCatalog.Active;
            var catalog = AssetDatabase.LoadAssetAtPath<WeaponCatalog>(Content + "Weapons/WeaponCatalog.asset");
            WeaponCatalog.SetActive(catalog);
            var screen = new RenderTexture(640, 360, 24);
            var camera = new GameObject("Camera", typeof(Camera));
            camera.transform.SetPositionAndRotation(new Vector3(0f, 3f, -9f), Quaternion.Euler(12f, 0f, 0f));
            camera.GetComponent<Camera>().targetTexture = screen;
            camera.tag = "MainCamera"; // how far away a player is counts from it
            var field = typeof(AssetRegistry).GetField("_localOverride", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            var art = AssetRegistry.LocalOverride;
            var old = ScriptableObject.CreateInstance<AssetRegistry>();
            foreach (var entry in art.Entries)
            {
                if (!entry.Id.StartsWith("moves.") && !entry.Id.StartsWith("wear."))
                {
                    old.Set(entry);
                }
            }

            var lines = new List<string>();
            foreach (var hunter in new[] { false, true, false, true })
            {
                field.SetValue(null, hunter ? art : old);
                var men = new List<Man>();
                for (var i = 0; i < Players; i++)
                {
                    men.Add(Create(registry, new Vector3(i % 5 * 1.6f - 3.2f, 0f, i / 5 * 1.8f)));
                }

                foreach (var from in new[] { "near", "far", "unseen" })
                {
                    camera.transform.SetPositionAndRotation(from == "far" ? new Vector3(0f, 12f, -50f) : new Vector3(0f, 3f, -9f), Quaternion.Euler(12f, from == "unseen" ? 180f : 0f, 0f));
                    var watch = new Stopwatch();
                    var worst = 0L;
                    var frame = 0;
                    var after = camera.AddComponent<After>();
                    after.Do = () =>
                    {
                        var start = watch.ElapsedTicks;
                        for (var i = 0; i < men.Count; i++)
                        {
                            Step(men[i], i, frame, catalog, watch);
                        }

                        if (frame > Warm)
                        {
                            worst = System.Math.Max(worst, watch.ElapsedTicks - start);
                        }

                        if (++frame == Warm)
                        {
                            watch.Reset();
                        }
                    };
                    while (frame < Warm + Frames)
                    {
                        yield return null;
                    }

                    after.Do = null;
                    Object.Destroy(after);
                    lines.Add($"{(hunter ? "hunter" : "old")} {from}: {watch.Elapsed.TotalMilliseconds / Frames:0.000} ms a frame for {Players}, " +
                              $"worst {worst * 1000.0 / Stopwatch.Frequency:0.000}");
                }

                men.ForEach(m => Object.Destroy(m.Root));
                yield return null;
            }

            Debug.Log("[Hunter Cost] " + string.Join("\n[Hunter Cost] ", lines));
            AssetRegistry.ResetLocalOverrideCache();
            WeaponCatalog.SetActive(before);
            Object.Destroy(old);
            Object.Destroy(camera);
            Object.Destroy(screen);
        }

        /// <summary>One frame of a player who walks, looks about, fires, reloads and changes weapons, each at another moment.</summary>
        private static void Step(Man man, int index, int frame, WeaponCatalog catalog, Stopwatch watch)
        {
            const float dt = 1f / 60f;
            var t = frame * dt + index * 0.37f;
            var cycle = t % 6f;
            var weapon = (index + (int)(t / 6f)) % catalog.Weapons.Length;
            var pitch = 30f * Mathf.Sin(t);
            var anim = new WeaponAnimInput { Phase = cycle > 0.9f && cycle < 2.9f && !catalog.Weapons[weapon].IsMelee ? WeaponPhase.Reloading : WeaponPhase.Ready, Aiming = cycle > 3f, StageSecondsLeft = -1f };
            var input = new WeaponViewInput { WeaponIndex = weapon, Anim = anim, AimPitch = pitch };
            var body = new CharacterAnimInput { Grounded = true, Velocity = new Vector3(Mathf.Sin(t), 0f, Mathf.Cos(t)) * 0.9f, AimPitch = pitch, Aiming = anim.Aiming };
            watch.Start();
            man.Driver.Drive(body, dt);
            man.View.Show(input, dt);
            if (cycle > 4f && cycle < 4f + dt)
            {
                man.View.Shot();
            }

            watch.Stop();
        }

        private static Man Create(AssetRegistry registry, Vector3 at)
        {
            var root = new GameObject("Player") { layer = LayerMask.NameToLayer("Player") };
            root.transform.position = at;
            root.SetActive(false);
            var man = new Man { Root = root, Driver = root.AddComponent<PlayerAnimationDriver>(), Visual = root.AddComponent<CharacterVisual>(), View = root.AddComponent<PlayerWeaponView>() };
            Set(man.Driver, "_definition", AssetDatabase.LoadAssetAtPath<CharacterAnimationDefinition>(Content + "Characters/PlayerAnimation.asset"));
            Set(man.Visual, "_registry", registry);
            Set(man.Visual, "_driver", man.Driver);
            Set(man.View, "_registry", registry);
            Set(man.View, "_visuals", AssetDatabase.LoadAssetAtPath<WeaponVisualDefinition>(Content + "Weapons/WeaponVisuals.asset"));
            Set(man.View, "_visual", man.Visual);
            Set(man.View, "_driver", man.Driver);
            root.SetActive(true);
            man.Visual.Gear?.Wear(new WornLook { Helmet = "helmet.combat", Vest = "armor.vest_light", Pack = "backpack.large" });
            return man;
        }

        private static void Set(Object target, string field, Object value)
        {
            var so = new SerializedObject(target);
            so.FindProperty(field).objectReferenceValue = value;
            so.ApplyModifiedPropertiesWithoutUndo();
        }
    }
}
#endif
