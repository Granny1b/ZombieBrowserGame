using Game.Core;
using Game.Net;
using UnityEngine;

namespace Game.Player
{
    /// <summary>
    /// Resolves where a shot taken now would go (ADR 003, D5): called by <see cref="ThirdPersonCameraRig"/> every frame
    /// right after it placed the camera, for the crosshair's blocked state. Implemented by the netcode adapter, which knows
    /// the predicted eye and the drawn remote players.
    /// </summary>
    public interface IAimProvider
    {
        bool TryResolveAim(Vector3 cameraPosition, Vector3 cameraForward, out AimResolution aim);
    }

    /// <summary>
    /// Third-person over-the-shoulder camera rig of the local player (ADR 003, D3: our own rig, no Cinemachine). The maths
    /// is in <see cref="CameraRigMath"/>, the values in <see cref="ThirdPersonCameraDefinition"/> (read every frame).
    /// Sits on the main camera (the grey-box generator adds it with its definition; <see cref="Follow"/> adds it with
    /// default values if missing).
    ///
    /// Frame order (no jitter): FishNet's TimeManager runs first in Update (ticks, then the graphics child's
    /// NetworkTickSmoother moves the graphics), <see cref="PlayerInputSampler"/> applies this frame's mouse look in
    /// Update, and this rig places the camera in LateUpdate from the smoothed graphics position and the sampler's yaw and
    /// pitch of the same frame.
    ///
    /// Features: pivot at the eye height it is given (<see cref="EyeHeight"/>, the predicted posture's), shoulder
    /// swap (Q, smoothed, over the head), aim zoom while right mouse is held (each weapon its own, <see cref="Weapon"/>: distance, shoulder and FOV; mouse sensitivity scaled by
    /// tan(fov/2)), collision with two sphere casts on level geometry only (<see cref="GameLayers.LevelMask"/>, never
    /// players), instant in and eased out, hides the local character when the camera is inside it, and a crosshair dot
    /// at the screen centre, tinted with a marker at the blocking point while the eye cannot see the aim point
    /// (<see cref="Aim"/>, step S10). Aiming is the sampler's Aim button (also sent in the input, so the server and other players
    /// see it); the shoulder side is client-only and never goes on the wire (D5). Pitch limits come from the movement
    /// definition (<see cref="PitchLimits"/>, shared with the server). Disabled on the dedicated server, which boots the
    /// same scene.
    /// </summary>
    [RequireComponent(typeof(Camera))]
    public sealed class ThirdPersonCameraRig : MonoBehaviour
    {
        [SerializeField] private ThirdPersonCameraDefinition _definition;

        private static readonly CameraSphereCast LevelCast = CastLevel;

        private Camera _camera;
        private Transform _target;
        private PlayerInputSampler _look;
        private CameraRigState _state;
        private bool _characterHidden;
        private Renderer[] _hiddenRenderers;
        private AimResolution _aim;
        private bool _hasAim;
        private Vector2 _recoilTarget; // yaw, pitch: degrees in the look's convention
        private Vector2 _recoil;
        private CameraFeel _feel;

        /// <summary>
        /// The look turns by the recoil the next shot will have (millidegrees, pitch positive up): the owner's predicted spray
        /// index, so the crosshair is where the next bullet goes (true aim). Set every frame.
        /// </summary>
        public void SetRecoil(int pitchMillideg, int yawMillideg) =>
            _recoilTarget = new Vector2(yawMillideg / 1000f, -pitchMillideg / 1000f);

        /// <summary>The recoil the camera shows now: yaw and pitch, degrees in the look's convention.</summary>
        public Vector2 Recoil => _recoil;

        /// <summary>
        /// The local player fired, or hit with a melee weapon: the camera kicks (<see cref="CameraFeel.ShotStrength"/>) as that
        /// weapon does. Through a scope every weapon kicks alike.
        /// </summary>
        public void Shot(float strength) => _feel.Shot(Scope > 0f ? Settings.Feel : _shown.Feel, strength);

        /// <summary>A kick that is not the weapon's (a kill).</summary>
        public void Kick(float strength) => _feel.Shot(Settings.Feel, strength);

        /// <param name="fromYaw">World yaw towards where the hit came from.</param>
        /// <param name="strength">0..1.</param>
        public void Hurt(float fromYaw, float strength) =>
            _feel.Hurt(Settings.Feel, _look != null ? Mathf.Sin((fromYaw - _look.Yaw) * Mathf.Deg2Rad) : 0f, strength);

        public void Land(float speed) => _feel.Land(Settings.Feel, speed);

        public void Footfall(float strength) => _feel.Footfall(Settings.Feel, strength);

        /// <summary>The values in use: the definition's, or the code defaults without one.</summary>
        public ThirdPersonCameraSettings Settings =>
            _definition != null ? _definition.Settings : ThirdPersonCameraSettings.Default;

        /// <summary>The weapon in the hands and what the player does with it. Set every frame.</summary>
        public WeaponCameraInput Weapon { get; set; }

        private WeaponCameraState _weapon;
        private ThirdPersonCameraSettings _shown = ThirdPersonCameraSettings.Default; // the settings with the weapon's own

        /// <summary>Eye height above the target's feet the pivot moves to (smoothed), metres. Set it when the posture changes.</summary>
        public float EyeHeight { get; set; } = 1.6f;

        /// <summary>
        /// Pitch limits of the followed player's posture, from its <see cref="CharacterMovementDefinition"/> (shared with
        /// the server, which clamps the input's pitch to the same values, so prediction and server agree). Handed to the
        /// input sampler every frame. Set it when the posture changes.
        /// </summary>
        public PitchLimits PitchLimits { get; set; } = PlayerMotorSettings.Default.StandPitch;

        /// <summary>The pose placed last frame (for aim code and debugging); valid when <see cref="HasPose"/>.</summary>
        public CameraRigPose Pose { get; private set; }

        /// <summary>A pose was placed since the rig started following its target.</summary>
        public bool HasPose { get; private set; }

        /// <summary>Resolves the aim each frame for the crosshair (the local player's netcode adapter); null = a plain dot.</summary>
        public IAimProvider Aim { get; set; }

        /// <summary>This frame's aim, valid when <see cref="HasAim"/>.</summary>
        public AimResolution CurrentAim => _aim;

        public bool HasAim => _hasAim;

        /// <summary>
        /// The magnifications of the scope on the weapon in the hands, smallest first; null or empty = none. With one, aiming
        /// goes on into it, the wheel changes the magnification, and it stays as chosen until another scope comes.
        /// </summary>
        public float[] ScopeZooms
        {
            get => _zooms;
            set
            {
                if (!ReferenceEquals(_zooms, value) && value != null && value.Length > 0 && !ReferenceEquals(_lastZooms, value))
                {
                    _zoomIndex = 0;
                    _lastZooms = value;
                }

                _zooms = value;
            }
        }

        private float[] _zooms;
        private float[] _lastZooms;
        private int _zoomIndex;

        /// <summary>The magnification chosen, 0 without a scope.</summary>
        public float ScopeZoom => _zooms != null && _zooms.Length > 0 ? _zooms[Mathf.Min(_zoomIndex, _zooms.Length - 1)] : 0f;

        /// <summary>How far the scope's picture is open, 0 = not looking through one (<see cref="CameraRigPose.Scope"/>).</summary>
        public float Scope => _target != null && HasPose ? Pose.Scope : 0f;

        /// <summary>The rig follows a local player (the HUD shows its reticle only then).</summary>
        public bool IsFollowing => _target != null;

        /// <summary>
        /// Draw the rig's own IMGUI crosshair dot and blocked marker (the fallback). The UGUI HUD (ADR 005 round 2,
        /// <c>Game.UI.GameHud</c>) turns it off and draws the class reticle and the blocked marker from
        /// <see cref="CurrentAim"/> instead.
        /// </summary>
        public bool DrawsCrosshair { get; set; } = true;

        /// <summary>The shoulder the camera sits over (camera-only, never sent; the tracer's fallback start mirrors it).</summary>
        public bool ShoulderLeft => _look != null && _look.ShoulderLeft;

        /// <summary>
        /// Makes the main camera follow <paramref name="target"/> (the smoothed graphics), looking where
        /// <paramref name="look"/> points, with the pivot at <paramref name="eyeHeight"/> and the look clamped to
        /// <paramref name="pitchLimits"/>. Returns the rig, or null without a main camera.
        /// </summary>
        public static ThirdPersonCameraRig Follow(Transform target, PlayerInputSampler look, float eyeHeight,
            PitchLimits pitchLimits)
        {
            var camera = Camera.main;
            if (camera == null)
            {
                Debug.LogWarning("[Player] No main camera to follow the local player with.");
                return null;
            }

            if (!camera.TryGetComponent<ThirdPersonCameraRig>(out var rig))
            {
                rig = camera.gameObject.AddComponent<ThirdPersonCameraRig>();
                Debug.LogWarning("[Player] The main camera has no ThirdPersonCameraRig; using default camera values " +
                                 "(regenerate the scene with Tools > Setup > Create Grey-Box Scene).");
            }

            rig.ShowCharacter();
            rig._target = target;
            rig._look = look;
            rig.EyeHeight = eyeHeight;
            rig.PitchLimits = pitchLimits;
            look.SetLook(rig.Settings.MouseDegreesPerPixel * GameSettings.Active.SpeedAt(0f), pitchLimits, GameSettings.Active.invert); // before the first frame's mouse look
            rig._state = default; // snap on the first frame
            rig._weapon = default;
            rig._shown = rig.Settings;
            rig.Weapon = default;
            rig.ScopeZooms = null;
            rig._recoil = rig._recoilTarget = Vector2.zero;
            rig._feel = default;
            rig._hasAim = false;
            rig.HasPose = false;
            return rig;
        }

        private void Awake()
        {
            _camera = GetComponent<Camera>();
            useGUILayout = false;

            // The dedicated server boots the same scene (so the main camera exists there), but has no local player
            // and must not spend time on the camera: switch it off.
            if (GameInfo.IsDedicatedServer)
            {
                enabled = false;
            }
        }

        private void OnDisable()
        {
            ShowCharacter();
            CameraZoom.Set(1f);
        }

        private void LateUpdate()
        {
            if (_target == null || _look == null)
            {
                return;
            }

            var settings = Settings;
            var steps = _look.TakeZoomSteps();
            if (steps != 0 && _zooms != null)
            {
                _zoomIndex = Mathf.Clamp(_zoomIndex + steps, 0, Mathf.Max(0, _zooms.Length - 1));
            }

            var follow = settings.Feel.RecoilFollowTime;
            _recoil = follow > 0f
                ? Vector2.Lerp(_recoilTarget, _recoil, Mathf.Exp(-Time.deltaTime / follow))
                : _recoilTarget;
            var input = new CameraRigInput
            {
                Feet = _target.position,
                EyeHeight = EyeHeight,
                Yaw = _look.Yaw + _recoil.x,
                Pitch = _look.Pitch + _recoil.y,
                ShoulderLeft = _look.ShoulderLeft,
                Aiming = _look.AimHeld,
                ScopeZoom = ScopeZoom,
            };

            var weapon = Weapon;
            weapon.Scoped = input.ScopeZoom > 1f;
            _shown = WeaponCamera.Step(ref _weapon, settings, weapon, Time.deltaTime);
            var pose = CameraRigMath.Step(ref _state, _shown, input, LevelCast, Time.deltaTime);
            _feel.Step(Time.unscaledDeltaTime);
            pose.Position += Vector3.up * _feel.Dip; // part of the pose: shots are aimed from where the picture is
            Pose = pose;
            HasPose = true;
            transform.SetPositionAndRotation(
                pose.Position + pose.Rotation * (Vector3.back * _feel.Push),
                pose.Rotation * Quaternion.Euler(0f, 0f, _feel.Roll));
            // A kick opens the view by its share: two degrees are nothing at 60 and a jump at 8.
            _camera.fieldOfView = pose.FieldOfView + _feel.Fov * (pose.Scope > 0f ? pose.SensitivityScale : 1f);
            CameraZoom.Set(1f / pose.SensitivityScale);
            _look.WheelZooms = pose.Scope > 0f;

            // Where a shot taken now would go, from the camera just placed (the crosshair's blocked state).
            _hasAim = Aim != null && Aim.TryResolveAim(pose.Position, pose.Rotation * Vector3.forward, out _aim);

            // Applies from the next frame's mouse look: the same on-screen turn rate when zoomed in.
            _look.SetLook(settings.MouseDegreesPerPixel * pose.SensitivityScale * GameSettings.Active.SpeedAt(pose.Scope), PitchLimits,
                GameSettings.Active.invert);

            if (pose.HideCharacter != _characterHidden)
            {
                if (pose.HideCharacter)
                {
                    HideCharacter();
                }
                else
                {
                    ShowCharacter();
                }
            }
        }

        /// <summary>
        /// Client-only crosshair: a dot at the screen centre (the camera ray), tinted while the eye cannot see the aim
        /// point, plus a small marker where the shot would be blocked (step S10).
        /// </summary>
        private void OnGUI()
        {
            var settings = Settings;
            var size = settings.CrosshairSize;
            if (!DrawsCrosshair || _target == null || Event.current.type != EventType.Repaint)
            {
                return;
            }

            var previous = GUI.color;
            var blocked = _hasAim && _aim.Blocked;
            if (size > 0f)
            {
                var centre = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
                DrawSquare(centre, size, blocked ? settings.CrosshairBlockedColor : Color.white);
            }

            var marker = settings.BlockedMarkerSize;
            if (blocked && marker > 0f && _camera != null)
            {
                var screen = _camera.WorldToScreenPoint(_aim.BlockPoint);
                if (screen.z > 0f)
                {
                    DrawSquare(new Vector2(screen.x, Screen.height - screen.y), marker, settings.CrosshairBlockedColor);
                }
            }

            GUI.color = previous;
        }

        private static void DrawSquare(Vector2 centre, float size, Color color)
        {
            GUI.color = new Color(0f, 0f, 0f, 0.6f * color.a);
            GUI.DrawTexture(new Rect(centre.x - size * 0.5f - 1f, centre.y - size * 0.5f - 1f, size + 2f, size + 2f),
                Texture2D.whiteTexture);
            GUI.color = color;
            GUI.DrawTexture(new Rect(centre.x - size * 0.5f, centre.y - size * 0.5f, size, size), Texture2D.whiteTexture);
        }

        // forceRenderingOff, not enabled: FishNetPredictedMotor uses Renderer.enabled to hide undrawn remote players.
        private void HideCharacter()
        {
            _hiddenRenderers = _target.GetComponentsInChildren<Renderer>(); // fresh: the model under it may change
            foreach (var r in _hiddenRenderers)
            {
                r.forceRenderingOff = true;
            }

            _characterHidden = true;
        }

        private void ShowCharacter()
        {
            if (_hiddenRenderers != null)
            {
                foreach (var r in _hiddenRenderers)
                {
                    if (r != null)
                    {
                        r.forceRenderingOff = false;
                    }
                }
            }

            _hiddenRenderers = null;
            _characterHidden = false;
        }

        private static bool CastLevel(Vector3 origin, Vector3 direction, float radius, float maxDistance, out float hitDistance)
        {
            if (Physics.SphereCast(origin, radius, direction, out var hit, maxDistance, GameLayers.LevelMask,
                    QueryTriggerInteraction.Ignore))
            {
                hitDistance = hit.distance;
                return true;
            }

            hitDistance = maxDistance;
            return false;
        }
    }
}
