using Game.Player;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Game.DevTools.Editor
{
    /// <summary>
    /// Makes the committed effect asset and its materials (<see cref="GameFeel"/>) when they are missing; values edited in
    /// the inspector are never overwritten.
    /// </summary>
    public static class GameFeelGenerator
    {
        public const string Folder = "Assets/Game/Content/Feel";
        public const string AssetPath = Folder + "/Resources/" + GameFeel.ResourceName + ".asset";

        [MenuItem("Tools/Setup/Create Game Feel Content", priority = 22)]
        public static void CreateFromMenu() => EditorTaskRunner.Run("Create Game Feel Content", EnsureCreated);

        /// <summary>Batch-mode entry point.</summary>
        public static void CreateFromCommandLine() => EditorTaskRunner.Run("Create Game Feel Content", EnsureCreated);

        internal static void EnsureCreated()
        {
            LocalAssetRegistrySetup.EnsureFolder(Folder + "/Resources");
            var feel = AssetDatabase.LoadAssetAtPath<GameFeel>(AssetPath);
            if (feel == null)
            {
                feel = ScriptableObject.CreateInstance<GameFeel>();
                AssetDatabase.CreateAsset(feel, AssetPath);
            }

            if (feel.Glow == null) feel.Glow = Create("FX_Glow", BlendMode.One, Vector4.zero, new Vector4(1000f, 1001f, 0f, 0f), 1f);
            if (feel.Smoke == null) feel.Smoke = Create("FX_Smoke", BlendMode.OneMinusSrcAlpha, Vector4.zero, new Vector4(1000f, 1001f, 0f, 0f), 1f);
            if (feel.Beam == null) feel.Beam = Create("FX_LootBeam", BlendMode.One, new Vector4(0.22f, 3.2f, 0f, 0f), new Vector4(26f, 45f, 1.6f, 0f), 1.6f);
            if (feel.Look == null) feel.Look = CreateLook();
            EditorUtility.SetDirty(feel);
            AssetDatabase.SaveAssets();
        }

        private static VolumeProfile CreateLook()
        {
            const string path = Folder + "/ScreenLook.asset";
            var profile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(path);
            if (profile != null)
            {
                return profile;
            }

            profile = ScriptableObject.CreateInstance<VolumeProfile>();
            AssetDatabase.CreateAsset(profile, path);

            var tones = Add<Tonemapping>(profile);
            tones.mode.Override(TonemappingMode.Neutral);

            var bloom = Add<Bloom>(profile);
            bloom.threshold.Override(1.02f); // only what is brighter than white: flashes, tracers, sparks, loot beams, the sun
            bloom.intensity.Override(0.55f);
            bloom.scatter.Override(0.62f);
            bloom.tint.Override(new Color(1f, 0.93f, 0.84f));
            bloom.highQualityFiltering.Override(false);
            bloom.downscale.Override(BloomDownscaleMode.Half);
            bloom.maxIterations.Override(5);

            var edge = Add<Vignette>(profile);
            edge.color.Override(Color.black);
            edge.intensity.Override(0.27f);
            edge.smoothness.Override(0.42f);

            var colours = Add<ColorAdjustments>(profile);
            colours.postExposure.Override(0.18f);
            colours.contrast.Override(15f);
            colours.saturation.Override(4f);

            var tint = Add<SplitToning>(profile); // cold shadows, warm light
            tint.shadows.Override(new Color(0.44f, 0.5f, 0.55f));
            tint.highlights.Override(new Color(0.56f, 0.5f, 0.43f));
            tint.balance.Override(-10f);

            var grain = Add<FilmGrain>(profile);
            grain.type.Override(FilmGrainLookup.Thin1);
            grain.intensity.Override(0.16f);
            grain.response.Override(0.8f);

            var split = Add<ChromaticAberration>(profile);
            split.intensity.Override(0.05f); // driven by ScreenFx
            EditorUtility.SetDirty(profile);
            return profile;
        }

        private static T Add<T>(VolumeProfile profile) where T : VolumeComponent
        {
            var component = profile.Add<T>();
            component.name = typeof(T).Name;
            component.hideFlags = HideFlags.HideInInspector | HideFlags.HideInHierarchy;
            AssetDatabase.AddObjectToAsset(component, profile);
            return component;
        }

        private static Material Create(string name, BlendMode destination, Vector4 pulse, Vector4 reach, float bright)
        {
            var path = $"{Folder}/{name}.mat";
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material != null)
            {
                return material;
            }

            var shader = AssetDatabase.LoadAssetAtPath<Shader>(Folder + "/FxSprite.shader");
            material = new Material(shader) { name = name };
            material.SetFloat("_DstBlend", (float)destination);
            material.SetVector("_Pulse", pulse);
            material.SetVector("_Reach", reach);
            material.SetColor("_BaseColor", new Color(bright, bright, bright, 1f));
            AssetDatabase.CreateAsset(material, path);
            return material;
        }
    }
}
