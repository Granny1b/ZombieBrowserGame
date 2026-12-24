using Game.Core;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace Game.Player
{
    /// <summary>What a <see cref="PictureLevel"/> means for a build's render settings.</summary>
    public struct PictureValues
    {
        /// <summary>Points drawn, as a share of the window's width.</summary>
        public float RenderScale;

        /// <summary><see cref="QualitySettings.lodBias"/>: from how far away things are drawn, and in detail.</summary>
        public float DetailBias;

        /// <summary>Points along one side of the sun's shadow picture.</summary>
        public int ShadowMap;

        /// <summary>
        /// The build's own values, changed by the level and the player's sharpness. The distance of the shadows never changes:
        /// below about 50 m the sun shines through the walls of the mall, and it saves nothing (ADR 027).
        /// </summary>
        public static PictureValues Of(GameSettings settings, PictureValues build)
        {
            var values = build;
            switch (settings.Picture)
            {
                case PictureLevel.Low:
                    values.RenderScale = Mathf.Max(GameSettings.SharpnessLeast * 0.01f, build.RenderScale * 0.75f);
                    values.DetailBias = build.DetailBias * 0.6f;
                    values.ShadowMap = Mathf.Max(1024, build.ShadowMap / 2);
                    break;
                case PictureLevel.High:
                    values.RenderScale = Mathf.Max(1f, build.RenderScale);
                    values.DetailBias = build.DetailBias * 1.5f;
                    values.ShadowMap = Mathf.Max(build.ShadowMap, 4096);
                    break;
            }

            if (settings.sharpness > 0)
            {
                values.RenderScale = settings.sharpness * 0.01f;
            }

            return values;
        }
    }

    /// <summary>
    /// Puts the player's picture settings to work (ADR 035). It draws with a copy of the build's render settings, made only
    /// when something differs: with the defaults nothing is touched, and nothing ever writes to <c>Assets/Settings</c>. The
    /// zombies' share is in <c>ZombieLookSettings</c>, the screen effects are <see cref="ScreenFx"/>.
    /// </summary>
    public static class PictureSettings
    {
        private static UniversalRenderPipelineAsset _build;
        private static UniversalRenderPipelineAsset _copy;
        private static PictureValues _values;
        private static int _vsync;

        /// <summary>The sharpness in use, percent.</summary>
        public static int Sharpness => Mathf.RoundToInt((_build != null ? PictureValues.Of(GameSettings.Active, _values).RenderScale : 1f) * 100f);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            if (!GameInfo.IsDedicatedServer && !Application.isBatchMode)
            {
                Begin();
                Application.quitting += End; // in the editor these are the project's own settings
            }
        }

        public static void Begin()
        {
            _build = QualitySettings.renderPipeline as UniversalRenderPipelineAsset;
            if (_build == null)
            {
                return;
            }

            _values = new PictureValues
            {
                RenderScale = _build.renderScale, DetailBias = QualitySettings.lodBias, ShadowMap = _build.mainLightShadowmapResolution,
            };
            _vsync = QualitySettings.vSyncCount;
            GameSettings.Changed += Apply;
            Apply();
        }

        /// <summary>Everything as the build has it.</summary>
        public static void End()
        {
            GameSettings.Changed -= Apply;
            Application.quitting -= End;
            if (_build == null)
            {
                return;
            }

            Use(_values);
            QualitySettings.vSyncCount = _vsync;
            if (_copy != null)
            {
                Object.DestroyImmediate(_copy);
            }

            _build = _copy = null;
        }

        private static void Apply()
        {
            Use(PictureValues.Of(GameSettings.Active, _values));
            if (Application.platform != RuntimePlatform.WebGLPlayer)
            {
                QualitySettings.vSyncCount = GameSettings.Active.vsync ? 1 : _vsync;
            }
        }

        private static void Use(PictureValues values)
        {
            if (!Mathf.Approximately(QualitySettings.lodBias, values.DetailBias))
            {
                QualitySettings.lodBias = values.DetailBias;
            }

            var isBuilds = Mathf.Approximately(values.RenderScale, _values.RenderScale) && values.ShadowMap == _values.ShadowMap;
            if (!isBuilds)
            {
                if (_copy == null)
                {
                    _copy = Object.Instantiate(_build);
                    _copy.name = _build.name + " (player)";
                    _copy.hideFlags = HideFlags.DontSave;
                }

                _copy.renderScale = values.RenderScale;
                _copy.mainLightShadowmapResolution = values.ShadowMap;
            }

            var wanted = isBuilds ? _build : _copy;
            if (QualitySettings.renderPipeline != wanted)
            {
                QualitySettings.renderPipeline = wanted; // the pipeline is built anew: only when it changes
            }
        }
    }
}
