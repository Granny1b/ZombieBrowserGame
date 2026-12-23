using Game.Core;
using Game.Net;
using Game.Net.Combat;
using Game.Weapons;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Game.Player
{
    /// <summary>
    /// Client only: the post-processing of the game, on top of the map's own colours. The steady look is the committed
    /// profile <see cref="GameFeel.Look"/>; this adds what moves: a shot and a hit split the colours at the screen's edge for
    /// a moment, pain closes the edge in red, and little health drains the colours. Runs in browsers; <c>?post=off</c> in the
    /// page address (or <c>-post off</c>) switches all of it off for a slow computer, and so do the player's settings.
    /// </summary>
    public sealed class ScreenFx : MonoBehaviour
    {
        private const float Priority = 50f; // above the map's
        private const float PunchSeconds = 0.09f;
        private const float PainSeconds = 0.45f;

        private Volume _volume;
        private Camera _camera;
        private bool _isOn;
        private bool _hasMapColours; // the camera had post-processing before this: the map's own colours need it
        private float _nextLook;
        private Vignette _vignette;
        private ChromaticAberration _split;
        private ColorAdjustments _colours;
        private float _edge, _saturation;
        private Color _edgeColour;
        private float _punch, _pain, _danger;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            var look = GameFeel.Active.Look;
            if (GameInfo.IsDedicatedServer || Application.isBatchMode || look == null || SwitchedOff(Application.absoluteURL, System.Environment.GetCommandLineArgs()))
            {
                return;
            }

            var go = new GameObject("Screen effects");
            DontDestroyOnLoad(go);
            go.AddComponent<ScreenFx>().Build(look);
        }

        /// <summary><c>post=off</c> in the page address, or <c>-post off</c>.</summary>
        public static bool SwitchedOff(string url, string[] arguments)
        {
            if (!string.IsNullOrEmpty(url) && url.IndexOf("post=off", System.StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }

            var at = arguments != null ? System.Array.IndexOf(arguments, "-post") : -1;
            return at >= 0 && at + 1 < arguments.Length && arguments[at + 1] == "off";
        }

        private void Build(VolumeProfile look)
        {
            var volume = gameObject.AddComponent<Volume>();
            volume.isGlobal = true;
            volume.priority = Priority;
            volume.sharedProfile = look;
            _volume = volume;
            var own = volume.profile; // a copy: the committed asset never changes in play mode
            own.TryGet(out _vignette);
            own.TryGet(out _split);
            own.TryGet(out _colours);
            if (_vignette != null) (_edge, _edgeColour) = (_vignette.intensity.value, _vignette.color.value);
            if (_colours != null) _saturation = _colours.saturation.value;
        }

        private void OnEnable()
        {
            ClientCombatEvents.LocalShot += OnShot;
            ClientCombatEvents.HitConfirmed += OnHit;
            ClientCombatEvents.Damaged += OnDamaged;
        }

        private void OnDisable()
        {
            ClientCombatEvents.LocalShot -= OnShot;
            ClientCombatEvents.HitConfirmed -= OnHit;
            ClientCombatEvents.Damaged -= OnDamaged;
        }

        private void OnShot(float strength) => _punch = Mathf.Max(_punch, 0.16f * strength);

        private void OnHit(HitConfirmInfo info)
        {
            if (info.Killed) _punch = Mathf.Max(_punch, 0.4f);
        }

        private void OnDamaged(DamagedInfo info) =>
            _pain = Mathf.Max(_pain, Mathf.Lerp(0.45f, 1f, info.AmountCentiHp * 0.01f / GameFeel.Active.HurtFullHp));

        /// <summary>0 = enough health, 1 = nearly dead.</summary>
        public static float Danger(float healthShare) => healthShare <= 0f ? 0f : Mathf.Clamp01(1f - healthShare / 0.45f);

        private void LateUpdate()
        {
            if ((_camera == null || !_camera.isActiveAndEnabled) && Time.unscaledTime >= _nextLook)
            {
                _nextLook = Time.unscaledTime + 0.5f;
                _camera = Camera.main;
                _isOn = !GameSettings.Active.screenEffects; // the camera has to be told
                _hasMapColours = _camera != null && _camera.GetUniversalAdditionalCameraData().renderPostProcessing;
            }

            if (_camera != null && _isOn != GameSettings.Active.screenEffects)
            {
                _isOn = !_isOn;
                _volume.enabled = _isOn;
                _camera.GetUniversalAdditionalCameraData().renderPostProcessing = _isOn || _hasMapColours;
            }

            var dt = Time.unscaledDeltaTime;
            _punch *= Mathf.Exp(-dt / PunchSeconds);
            _pain *= Mathf.Exp(-dt / PainSeconds);
            var catalog = WeaponCatalog.Active;
            var most = catalog != null && catalog.Rules != null ? catalog.Rules.MaxHealthCentiHp : 10000;
            var share = NetServices.LocalPlayer != null ? ClientCombatEvents.LocalHealthCentiHp / (float)most : 1f;
            // The effect is eased, not the health: on the way to and from 0 the health passes "nearly dead".
            _danger = Mathf.MoveTowards(_danger, Danger(Mathf.Clamp01(share)), dt * 3f);
            var danger = _danger;
            if (_split != null)
            {
                var split = Mathf.Clamp01(_punch + 0.6f * _pain + 0.12f * danger);
                _split.active = split > 0.01f; // costs three texture reads per pixel only while it is seen
                _split.intensity.value = split;
            }

            if (_vignette != null)
            {
                _vignette.intensity.value = Mathf.Clamp01(_edge + 0.18f * _pain + 0.12f * danger);
                _vignette.color.value = Color.Lerp(_edgeColour, new Color(0.3f, 0f, 0f), Mathf.Clamp01(_pain + 0.35f * danger));
            }

            if (_colours != null)
            {
                _colours.saturation.value = _saturation - 55f * danger;
            }
        }
    }
}
