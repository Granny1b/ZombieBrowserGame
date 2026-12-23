using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.Core;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Game.DevTools.ModelManager
{
    /// <summary>
    /// Takes pictures of any model in a scene of its own: a person stands at ease, an effect is caught in the middle of it.
    /// Dispose it, also before a domain reload.
    /// </summary>
    public sealed class ModelStage : IDisposable
    {
        private const float FieldOfView = 24f;
        private const int MostPixels = 1600;

        private readonly PreviewRenderUtility _preview = new PreviewRenderUtility();
        private RenderTexture _target;
        private GameObject _model, _holder;
        private GameObject _source;
        private readonly List<Material> _copies = new List<Material>();
        private Bounds _bounds;

        public ModelStage()
        {
            _preview.ambientColor = new Color(0.45f, 0.46f, 0.5f);
            _preview.lights[0].intensity = 1.4f;
            _preview.lights[1].intensity = 0.6f;
        }

        /// <summary>Puts a model on the stage. Null takes the last one away.</summary>
        public void Show(GameObject prefab)
        {
            if (prefab == _source && _model != null)
            {
                return;
            }

            if (_holder != null)
            {
                Object.DestroyImmediate(_holder);
            }

            DropCopies();
            (_source, _model, _holder) = (prefab, null, null);
            if (prefab == null)
            {
                return;
            }

            _holder = new GameObject("Stage") { hideFlags = HideFlags.HideAndDontSave };
            _preview.AddSingleGO(_holder);
            _model = _preview.InstantiatePrefabInScene(prefab);
            _model.transform.SetParent(_holder.transform, false);
            _model.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            _model.SetActive(true);
            UseCopies(_model);
            StandAtEase(_model);
            foreach (var system in _model.GetComponentsInChildren<ParticleSystem>(true))
            {
                system.Simulate(Mathf.Min(0.25f, system.main.duration * 0.3f), false, true);
            }

            foreach (var skin in _model.GetComponentsInChildren<SkinnedMeshRenderer>())
            {
                skin.forceMatrixRecalculationPerRender = true;
                skin.updateWhenOffscreen = true;
            }

            _bounds = Measure();
        }

        /// <summary>Drawing a material can change it (see <see cref="ModelFacts"/>), and the owner's files are only looked at here.</summary>
        private void UseCopies(GameObject model)
        {
            var copies = new Dictionary<Material, Material>();
            foreach (var renderer in model.GetComponentsInChildren<Renderer>(true))
            {
                var materials = renderer.sharedMaterials;
                for (var i = 0; i < materials.Length; i++)
                {
                    if (materials[i] == null)
                    {
                        continue;
                    }

                    if (!copies.TryGetValue(materials[i], out var copy))
                    {
                        copies[materials[i]] = copy = Object.Instantiate(materials[i]);
                        copy.hideFlags = HideFlags.HideAndDontSave;
                        _copies.Add(copy);
                    }

                    materials[i] = copy;
                }

                renderer.sharedMaterials = materials;
            }
        }

        private void DropCopies()
        {
            foreach (var copy in _copies.Where(c => c != null))
            {
                Object.DestroyImmediate(copy);
            }

            _copies.Clear();
        }

        /// <summary>A person with movements takes the first moment of standing still; without them the arms stay out.</summary>
        private static void StandAtEase(GameObject model)
        {
            var animator = model.GetComponentInChildren<Animator>();
            var moves = animator != null ? animator.runtimeAnimatorController : null;
            if (moves == null && animator != null && animator.avatar != null && animator.avatar.isHuman && ModelSlots.Local != null &&
                ModelSlots.Local.TryGet(AssetRegistry.PlayerCharacterId, out var player))
            {
                moves = player.Controller; // people move like the player in the game
            }

            var clips = moves != null ? moves.animationClips : Array.Empty<AnimationClip>();
            bool Has(AnimationClip clip, string word) => clip.name.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0;
            var idle = clips.Where(c => c != null && Has(c, "Idle")).OrderBy(c => Has(c, "Crouch") || Has(c, "Crawl")).FirstOrDefault();
            if (idle != null)
            {
                var place = (animator.transform.localPosition, animator.transform.localRotation);
                idle.SampleAnimation(animator.gameObject, 0f);
                (animator.transform.localPosition, animator.transform.localRotation) = place;
            }
        }

        private Bounds Measure()
        {
            var isFirst = true;
            var all = new Bounds(Vector3.zero, Vector3.one);
            foreach (var renderer in ModelFacts.Shown(_model))
            {
                if (renderer.bounds.size == Vector3.zero)
                {
                    continue;
                }

                if (isFirst)
                {
                    (all, isFirst) = (renderer.bounds, false);
                }
                else
                {
                    all.Encapsulate(renderer.bounds);
                }
            }

            return all;
        }

        /// <summary>
        /// Draws what is on the stage. <paramref name="yaw"/> 180 looks at the front, 90 at the left side. The texture belongs to
        /// the stage and is drawn over by the next call; null without graphics or without a model.
        /// </summary>
        public Texture Render(int width, int height, float yaw, float pitch, float zoom, Color background)
        {
            if (_model == null || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            {
                return null;
            }

            // Twice as large and shown smaller gives smooth edges: MSAA draws nothing here (see WeaponHoldPreview).
            var larger = Mathf.Min(2f, (float)MostPixels / Mathf.Max(width, height, 1));
            width = Mathf.Clamp(Mathf.RoundToInt(width * larger), 16, MostPixels);
            height = Mathf.Clamp(Mathf.RoundToInt(height * larger), 16, MostPixels);
            if (_target == null || _target.width != width || _target.height != height)
            {
                Release();
                _target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
                {
                    filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave,
                };
            }

            var camera = _preview.camera;
            var rotation = Quaternion.Euler(Mathf.Clamp(pitch, -89f, 89f), yaw, 0f);
            var aspect = (float)width / height;
            Fit(rotation, aspect, out var half);
            var radius = Mathf.Max(_bounds.extents.magnitude, 0.01f);
            var distance = Mathf.Max(half, 0.005f) * 1.08f / (Mathf.Tan(FieldOfView * 0.5f * Mathf.Deg2Rad) * Mathf.Clamp(zoom, 0.2f, 20f)) + radius * 0.5f;
            _preview.lights[0].transform.rotation = Quaternion.Euler(45f, yaw + 35f, 0f);
            _preview.lights[1].transform.rotation = Quaternion.Euler(15f, yaw - 100f, 0f);
            _preview.BeginPreview(new Rect(0f, 0f, width, height), GUIStyle.none);
            try
            {
                camera.transform.SetPositionAndRotation(_bounds.center - rotation * Vector3.forward * distance, rotation);
                camera.fieldOfView = FieldOfView;
                camera.nearClipPlane = Mathf.Max(0.005f, distance - radius * 2f);
                camera.farClipPlane = distance + radius * 3f;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = background;
                camera.targetTexture = _target;
                camera.aspect = aspect;
                _preview.Render(true, false);
            }
            finally
            {
                _preview.EndPreview();
            }

            return _target;
        }

        /// <summary>Half the height the picture must have for the whole model to be on it.</summary>
        private void Fit(Quaternion rotation, float aspect, out float half)
        {
            half = 0f;
            var back = Quaternion.Inverse(rotation);
            for (var i = 0; i < 8; i++)
            {
                var corner = back * Vector3.Scale(_bounds.extents, new Vector3((i & 1) * 2 - 1, (i >> 1 & 1) * 2 - 1, (i >> 2 & 1) * 2 - 1));
                half = Mathf.Max(half, Mathf.Abs(corner.y), Mathf.Abs(corner.x) / aspect);
            }
        }

        private void Release()
        {
            if (_target != null)
            {
                _preview.camera.targetTexture = null;
                Object.DestroyImmediate(_target);
                _target = null;
            }
        }

        public void Dispose()
        {
            Release();
            if (_holder != null)
            {
                Object.DestroyImmediate(_holder);
            }

            DropCopies();
            _preview.Cleanup();
        }
    }

    /// <summary>
    /// Small pictures of models for lists. A picture that was made once is kept in Unity's Library folder, so the next time the
    /// list is there at once.
    /// </summary>
    public sealed class ModelPictures : IDisposable
    {
        public static readonly Color Background = new Color(0.24f, 0.25f, 0.27f);

        private const int Width = 240, Height = 180;
        private const string Folder = "Library/ModelManager";

        private readonly Dictionary<string, Texture2D> _made = new Dictionary<string, Texture2D>();
        private ModelStage _stage;

        /// <summary>The view that shows most of it: weapons from the side, everything else from the front and a little from the side.</summary>
        public static float YawFor(ModelNeed need) => need == ModelNeed.Weapon ? 270f : 205f;

        public static float PitchFor(ModelNeed need) => need == ModelNeed.Weapon ? 5f : need == ModelNeed.Stain ? 80f : 12f;

        /// <summary>The picture when it is ready, without making one.</summary>
        public Texture TryGet(Object model, ModelNeed need)
        {
            if (model is Sprite sprite)
            {
                return sprite.texture;
            }

            var key = Key(model, need);
            if (key == null)
            {
                return null;
            }

            if (_made.TryGetValue(key, out var picture))
            {
                return picture;
            }

            var file = $"{Folder}/{key}.png";
            if (!File.Exists(file))
            {
                return null;
            }

            picture = new Texture2D(2, 2, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            if (!picture.LoadImage(File.ReadAllBytes(file)))
            {
                Object.DestroyImmediate(picture);
                return null;
            }

            return _made[key] = picture;
        }

        /// <summary>Makes the picture; null when there is nothing to see or no graphics.</summary>
        public Texture Take(GameObject model, ModelNeed need)
        {
            var key = Key(model, need);
            if (key == null)
            {
                return null;
            }

            _stage ??= new ModelStage();
            _stage.Show(model);
            // The first picture inside a window can come out with only a corner drawn: the second one counts.
            _stage.Render(Width, Height, YawFor(need), PitchFor(need), 1f, Background);
            var drawn = _stage.Render(Width, Height, YawFor(need), PitchFor(need), 1f, Background) as RenderTexture;
            if (drawn == null)
            {
                return null;
            }

            var small = RenderTexture.GetTemporary(Width, Height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            Graphics.Blit(drawn, small);
            var before = RenderTexture.active;
            RenderTexture.active = small;
            var picture = new Texture2D(Width, Height, TextureFormat.RGB24, false) { hideFlags = HideFlags.HideAndDontSave };
            picture.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
            picture.Apply();
            RenderTexture.active = before;
            RenderTexture.ReleaseTemporary(small);
            Directory.CreateDirectory(Folder);
            File.WriteAllBytes($"{Folder}/{key}.png", picture.EncodeToPNG());
            if (_made.TryGetValue(key, out var old) && old != null)
            {
                Object.DestroyImmediate(old);
            }

            return _made[key] = picture;
        }

        /// <summary>Another picture when the model or anything it is made of changed.</summary>
        private static string Key(Object model, ModelNeed need)
        {
            var path = AssetDatabase.GetAssetPath(model);
            return string.IsNullOrEmpty(path) ? null : $"{AssetDatabase.AssetPathToGUID(path)}_{AssetDatabase.GetAssetDependencyHash(path)}_{YawFor(need):0}_3";
        }

        public void Dispose()
        {
            _stage?.Dispose();
            _stage = null;
            foreach (var picture in _made.Values.Where(p => p != null))
            {
                Object.DestroyImmediate(picture);
            }

            _made.Clear();
        }
    }
}
