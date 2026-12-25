using System;
using System.Collections.Generic;
using System.IO;
using Game.DevTools.Editor;
using Game.Player;
using Game.Weapons;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.PlayerLoop;

namespace Game.DevTools.AnimationReview
{
    /// <summary>
    /// The animation review (Documentation/Animation): plays every weapon through every animation with the game's own
    /// components at 60 Hz, measures each frame, and writes <c>measurements.json</c> and two contact sheets per animation
    /// (<see cref="AnimationReviewStage.Views"/>) to <c>client/AnimationReview/</c> (git-ignored: the pictures show paid
    /// models). Menu <c>Tools &gt; Animation &gt; Review</c>, or in batch, without -quit:
    /// <c>-executeMethod Game.DevTools.AnimationReview.AnimationReview.RunFromCommandLine [-reviewOut folder]
    /// [-reviewWeapons ar_carbine,...] [-reviewStates idle,...] [-reviewPictures on|off] [-reviewKeys seconds,...]
    /// [-reviewSkin on|off (off = without what is measured on the skin: much faster)]
    /// [-reviewWear helmet.combat,armor.vest_light,backpack.large[,broken][;another set;...]]</c>.
    /// </summary>
    public static class AnimationReview
    {
        private const string Key = "Game.AnimationReview";
        private const float Dt = 1f / 60f;
        private const float Settle = 1.5f;
        private const int DeepEvery = 5; // fingers and visibility; the weapon in the body is measured in every frame

        [Serializable]
        private sealed class Options
        {
            public string Out = "AnimationReview/latest";
            public string[] Weapons = Array.Empty<string>();
            public string[] States = Array.Empty<string>();
            public bool Pictures = true;
            public bool Skin = true;
            public float[] Keys = Array.Empty<float>(); // pictures at these seconds instead of the scenario's moments
            public string[] Wear = { string.Empty }; // sets of item ids and "broken", everything is reviewed in each
            public bool Exit;
        }

        [Serializable]
        internal sealed class Report
        {
            public string Unity;
            public string Character;
            public float CharacterHeight;
            public float SampleHz;
            public AnimationResult[] Results;
        }

        /// <summary>The system in the player loop that runs after the Animator and every LateUpdate.</summary>
        private struct ReviewLateUpdate
        {
        }

        private static IEnumerator<int> _run;
        private static int _errors;

        [MenuItem("Tools/Animation/Review All Weapons")]
        private static void ReviewAll() => Begin(new Options());

        public static void RunFromCommandLine()
        {
            var o = new Options { Exit = true };
            var args = Environment.GetCommandLineArgs();
            for (var i = 0; i + 1 < args.Length; i++)
            {
                switch (args[i])
                {
                    case "-reviewOut": o.Out = args[i + 1]; break;
                    case "-reviewWeapons": o.Weapons = args[i + 1].Split(','); break;
                    case "-reviewStates": o.States = args[i + 1].Split(','); break;
                    case "-reviewWear": o.Wear = args[i + 1].Split(';'); break;
                    case "-reviewPictures": o.Pictures = args[i + 1] != "off"; break;
                    case "-reviewSkin": o.Skin = args[i + 1] != "off"; break;
                    case "-reviewKeys": o.Keys = Array.ConvertAll(args[i + 1].Split(','), k => float.Parse(k, System.Globalization.CultureInfo.InvariantCulture)); break;
                }
            }

            WeaponVisualsGenerator.Regenerate(); // the holds as in the code; how a weapon feels stays as it was set
            Begin(o);
        }

        private static void Begin(Options o)
        {
            if (!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
            {
                return;
            }

            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
            SessionState.SetString(Key, JsonUtility.ToJson(o));
            EditorApplication.isPlaying = true;
        }

        [InitializeOnLoadMethod]
        private static void Hook() => EditorApplication.playModeStateChanged += Changed;

        private static void Changed(PlayModeStateChange change)
        {
            var json = SessionState.GetString(Key, string.Empty);
            if (change != PlayModeStateChange.EnteredPlayMode || json.Length == 0)
            {
                return;
            }

            SessionState.EraseString(Key);
            var options = JsonUtility.FromJson<Options>(json);
            Time.captureDeltaTime = Dt;
            Application.logMessageReceived += Count;
            _run = Run(options);
            var loop = PlayerLoop.GetCurrentPlayerLoop();
            for (var i = 0; i < loop.subSystemList.Length; i++)
            {
                if (loop.subSystemList[i].type != typeof(PreLateUpdate))
                {
                    continue;
                }

                var systems = new List<PlayerLoopSystem>(loop.subSystemList[i].subSystemList);
                var scripts = systems.FindIndex(s => s.type == typeof(PreLateUpdate.ScriptRunBehaviourLateUpdate));
                systems.Insert(scripts, new PlayerLoopSystem { type = typeof(AnimationRecording), updateDelegate = () => _afterAnimator?.Invoke() });
                systems.Add(new PlayerLoopSystem { type = typeof(ReviewLateUpdate), updateDelegate = () => Step(options) });
                loop.subSystemList[i].subSystemList = systems.ToArray();
            }

            PlayerLoop.SetPlayerLoop(loop);
        }

        private static void Count(string text, string stack, LogType type)
        {
            if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
            {
                _errors++;
            }
        }

        private static System.Action _afterAnimator;

        private static void Step(Options options)
        {
            if (_run == null)
            {
                return;
            }

            var code = 0;
            try
            {
                if (_run.MoveNext())
                {
                    return;
                }
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                code = 1;
            }

            _run = null;
            Time.captureDeltaTime = 0f;
            Application.logMessageReceived -= Count;
            Debug.Log($"[Animation Review] done, exit {code}");
            if (options.Exit)
            {
                EditorApplication.Exit(code);
            }
            else
            {
                EditorApplication.isPlaying = false;
            }
        }

        /// <summary>One step per frame, in LateUpdate.</summary>
        private static IEnumerator<int> Run(Options o)
        {
            var folder = Path.GetFullPath(o.Out);
            Directory.CreateDirectory(folder);
            var results = new List<AnimationResult>();
            using var stage = new AnimationReviewStage();
            var motor = PlayerMotorSettings.Default;
            var acceleration = motor.RunSpeed / motor.AccelerationTime;
            var height = 0f;
            var character = string.Empty;
            for (var w = 0; w < stage.Catalog.Weapons.Length; w++)
            {
                var weapon = stage.Catalog.Weapons[w];
                var name = weapon.Id.Replace("weapon.", string.Empty);
                var other = stage.Catalog.IndexOf(weapon.Slot == Game.Net.Combat.WeaponSlot.Sidearm ? "weapon.ar_carbine" : "weapon.pistol_light"); // what it is changed for: another slot
                if (o.Weapons.Length > 0 && Array.IndexOf(o.Weapons, name) < 0)
                {
                    continue;
                }

                var scenarios = ReviewScenario.All(weapon, stage.Catalog.Weapons[other]);
                if (Array.Exists(o.States, s => s.StartsWith("legs", StringComparison.Ordinal)))
                {
                    scenarios.AddRange(ReviewScenario.Legs());
                }

                foreach (var (scenario, look, title) in Dressed(scenarios, o.Wear))
                {
                    if (o.States.Length > 0 && !Array.Exists(o.States, s => scenario.Name == s || s.StartsWith("legs", StringComparison.Ordinal) && scenario.Name.StartsWith(s + "_", StringComparison.Ordinal)))
                    {
                        continue;
                    }

                    _errors = 0;
                    stage.Spawn(scenario.Slope);
                    stage.Catalog.StarterKit.TryBuild(stage.Catalog, w, out var kit, out _); // everything a player has on the body, as in the game
                    stage.View.Carry(kit.Primary.HasWeapon ? kit.Primary.WeaponIndex : -1, kit.Secondary.HasWeapon ? kit.Secondary.WeaponIndex : -1,
                        kit.Sidearm.HasWeapon ? kit.Sidearm.WeaponIndex : -1, kit.Melee.HasWeapon ? kit.Melee.WeaponIndex : -1);
                    stage.Visual.Gear?.Wear(look);
                    var renderer = stage.Visual.Instance != null ? stage.Visual.Instance.GetComponentInChildren<SkinnedMeshRenderer>() : null;
                    if (renderer == null)
                    {
                        throw new InvalidOperationException("The review needs the local character (Tools > Setup > Create Local Asset Registry).");
                    }

                    renderer.forceMatrixRecalculationPerRender = true; // else the pictures show the body one frame behind its weapon
                    var body = new SkinnedBody(renderer, stage.Visual.Animator);
                    height = body.Height;
                    character = stage.Visual.Instance.name;
                    var recording = new AnimationRecording(stage, body, weapon, scenario.Name);
                    _afterAnimator = () => recording.LeftClip = stage.Root.InverseTransformPoint(stage.View.LeftArm.PalmPosition);
                    var keys = o.Keys.Length > 0 ? Array.ConvertAll(o.Keys, k => k / scenario.Seconds) : scenario.Keys;
                    var columns = keys.Length;
                    var whole = new Texture2D(columns * AnimationReviewStage.Cell, 5 * AnimationReviewStage.Cell, TextureFormat.RGB24, false);
                    var close = new Texture2D(whole.width, whole.height, TextureFormat.RGB24, false);
                    var velocity = scenario.At(-Settle).Body.Velocity;
                    var key = 0;
                    yield return 0; // the Animator's first frame
                    var settle = Mathf.RoundToInt(Settle / Dt);
                    var frames = Mathf.RoundToInt(scenario.Seconds / Dt);
                    for (var i = -settle; i < frames; i++)
                    {
                        var t = i * Dt;
                        var m = scenario.At(t);
                        var fall = m.Body.Velocity.y;
                        m.Body.Velocity.y = 0f;
                        velocity = Vector3.MoveTowards(velocity, m.Body.Velocity, acceleration * Dt); // as the motor speeds up
                        m.Body.Velocity = velocity + Vector3.up * fall;
                        stage.Move(velocity * Dt, m.Height, m.Body.Yaw);
                        stage.Driver.Drive(m.Body, Dt);
                        if (m.Shot)
                        {
                            stage.View.Shot();
                        }

                        stage.Wall(m.Wall);
                        stage.View.Inspect = m.Inspect - 1f;
                        stage.View.Show(new WeaponViewInput
                        {
                            Own = true, WeaponIndex = m.OtherWeapon ? other : w, Anim = m.Weapon,
                            AimPitch = m.Body.AimPitch, Posture = m.Body.Posture,
                        }, Dt);
                        stage.Frame(m, Dt);
                        if (i >= 0)
                        {
                            recording.Add(m, t, Dt, i % DeepEvery == 0, o.Skin);
                            if (o.Pictures && key < columns && t >= keys[key] * scenario.Seconds - 1e-4f)
                            {
                                stage.Read(whole, close, key++);
                            }
                        }

                        yield return 0;
                    }

                    recording.WriteTrace($"{folder}/{name}__{title}.csv");
                    var result = recording.Finish(scenario, _errors);
                    results.Add(result);
                    Debug.Log($"[Animation Review] {name} {title}: {(result.Failed.Length == 0 ? "numbers pass" : string.Join("; ", result.Failed))}");
                    if (o.Pictures)
                    {
                        Save(whole, $"{folder}/{name}__{title}__body.jpg");
                        Save(close, $"{folder}/{name}__{title}__close.jpg");
                    }

                    UnityEngine.Object.DestroyImmediate(whole);
                    UnityEngine.Object.DestroyImmediate(close);
                }
            }

            File.WriteAllText(folder + "/measurements.json", JsonUtility.ToJson(new Report
            {
                Unity = Application.unityVersion, Character = character, CharacterHeight = height, SampleHz = 1f / Dt,
                Results = results.ToArray(),
            }, true));
        }

        private static IEnumerable<(ReviewScenario Scenario, WornLook Look, string Title)> Dressed(List<ReviewScenario> scenarios, string[] sets)
        {
            foreach (var scenario in scenarios)
            {
                for (var i = 0; i < sets.Length; i++)
                {
                    yield return (scenario, Worn(sets[i].Split(',')), sets.Length > 1 ? $"{scenario.Name}__wear{i}" : scenario.Name);
                }
            }
        }

        private static WornLook Worn(string[] items)
        {
            string Of(string kind) => Array.Find(items, i => i.StartsWith(kind, StringComparison.Ordinal));
            var broken = Array.IndexOf(items, "broken") >= 0;
            return new WornLook { Helmet = Of("helmet."), Vest = Of("armor."), Pack = Of("backpack."), HelmetBroken = broken, VestBroken = broken };
        }

        private static void Save(Texture2D sheet, string path)
        {
            sheet.Apply();
            File.WriteAllBytes(path, sheet.EncodeToJPG(88));
        }
    }
}
