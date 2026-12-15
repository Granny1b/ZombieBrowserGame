using Game.Net;
using UnityEngine;
using UnityEngine.InputSystem;
using PlayerInput = Game.Net.PlayerInput; // not UnityEngine.InputSystem.PlayerInput

namespace Game.Player
{
    /// <summary>
    /// The crouch toggle (C or Left Ctrl) as the absolute posture the input requests (ADR 003 step S8). A press flips
    /// <see cref="Requested"/>. Jump and Sprint presses do not touch it: the simulation itself stands a crouched player up
    /// for them where the standing capsule fits, and the toggle follows the simulated posture when it goes from Crouch to
    /// Stand (<see cref="FollowSimulated"/>, after every predicted tick). So a Jump or Sprint refused under a ceiling
    /// leaves no hidden stand-up request behind (the player stays crouched at the tunnel exit), and the next press
    /// always does the opposite of what the player sees. A C press under a ceiling asks to stand up, which happens once
    /// the standing capsule fits; pressing C again before that cancels it.
    /// </summary>
    public struct PostureToggle
    {
        private Posture _lastSimulated;
        private bool _hasSimulated;

        /// <summary>The posture the input asks for (Stand or Crouch).</summary>
        public Posture Requested;

        /// <summary>C or Left Ctrl pressed: ask for the other posture.</summary>
        public void Toggle() => Requested = Requested == Posture.Crouch ? Posture.Stand : Posture.Crouch;

        /// <summary>
        /// The posture of the newest predicted tick. When it went from Crouch to Stand (a Jump or Sprint stood the player
        /// up, or the requested stand-up finally fitted), the toggle becomes Stand, so the next press crouches again.
        /// </summary>
        public void FollowSimulated(Posture simulated)
        {
            simulated = PlayerMotorSimulation.SimulatedPosture(simulated);
            if (_hasSimulated && _lastSimulated == Posture.Crouch && simulated == Posture.Stand)
            {
                Requested = Posture.Stand;
            }

            _lastSimulated = simulated;
            _hasSimulated = true;
        }
    }

    /// <summary>
    /// Keyboard and mouse input of the local player (Input System only). WASD moves, Shift sprints (held), Space jumps,
    /// the mouse turns while the cursor is locked, left mouse fires, right mouse aims (held), Left Alt toggles walking,
    /// C or Left Ctrl toggles crouching. Click into the game to lock the cursor, Escape to free it (for the connect
    /// panel). Mouse look is read every frame; Jump and Fire pressed between two ticks are kept until the next tick reads
    /// them, so short presses are never lost. Toggles are sent as absolute states (<see cref="PlayerButtons.Walk"/>
    /// held, <see cref="PlayerInput.RequestedPosture"/>), never as edges, so a lost input cannot flip them.
    /// Everything that is input goes into <see cref="PlayerInput"/> (pitch, aim, walk, posture), and the camera rig reads
    /// the same values (<see cref="AimHeld"/>, <see cref="Pitch"/>). Camera-only: Q toggles <see cref="ShoulderLeft"/>
    /// (never sent, ADR 003 D5). Mouse sensitivity comes from the camera rig and the pitch limits from the movement
    /// definition (<see cref="SetLook"/>, every frame); without a rig the code defaults apply.
    /// </summary>
    public sealed class PlayerInputSampler : MonoBehaviour, IPlayerInputSource
    {
        private float _mouseDegreesPerPixel = ThirdPersonCameraSettings.Default.MouseDegreesPerPixel;
        private PitchLimits _pitchLimits = PlayerMotorSettings.Default.StandPitch;

        private bool _jumpLatched;
        private bool _fireLatched;

        /// <summary>Facing used for movement and the follow camera, degrees.</summary>
        public float Yaw { get; private set; }

        /// <summary>Camera pitch, degrees (positive looks down).</summary>
        public float Pitch { get; private set; } = 15f;

        public bool LookActive => Cursor.lockState == CursorLockMode.Locked;

        /// <summary>Right mouse held while the mouse is captured: the Aim button of the input, and the camera's zoom.</summary>
        public bool AimHeld { get; private set; }

        /// <summary>Walk toggle (Left Alt): sent as the held Walk button.</summary>
        public bool WalkToggled { get; private set; }

        private PostureToggle _posture;

        /// <summary>
        /// The posture the player asks for (C or Left Ctrl toggles Stand and Crouch; it follows the simulation when a Jump
        /// or Sprint stands a crouched player up, see <see cref="PostureToggle"/>): sent as an absolute value.
        /// </summary>
        public Posture RequestedPosture => _posture.Requested;

        /// <summary>The owner's motor reports the posture of every newly predicted tick (<see cref="PostureToggle.FollowSimulated"/>).</summary>
        public void FollowSimulatedPosture(Posture simulated) => _posture.FollowSimulated(simulated);

        /// <summary>Over the left shoulder (Q toggles). Client-only camera choice; never sent.</summary>
        public bool ShoulderLeft { get; private set; }

        public void SetYaw(float yaw) => Yaw = yaw;

        /// <summary>
        /// Mouse look tuning, set by the camera rig every frame: degrees per pixel (already scaled for the zoom) and the
        /// pitch limits of the player's posture (from the movement definition; the server clamps to the same values).
        /// </summary>
        public void SetLook(float degreesPerPixel, PitchLimits pitchLimits)
        {
            _mouseDegreesPerPixel = degreesPerPixel;
            _pitchLimits = pitchLimits;
            Pitch = _pitchLimits.Clamp(Pitch);
        }

        private void Update()
        {
            var keyboard = Keyboard.current;
            var mouse = Mouse.current;

            if (keyboard != null && keyboard.escapeKey.wasPressedThisFrame)
            {
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
            }

            if (mouse == null)
            {
                AimHeld = false;
                return;
            }

            AimHeld = LookActive && mouse.rightButton.isPressed;
            if (!LookActive)
            {
                // The first click only captures the mouse (browsers require a click for pointer lock).
                if (mouse.leftButton.wasPressedThisFrame && !IsPointerOverImgui(mouse))
                {
                    Cursor.lockState = CursorLockMode.Locked;
                    Cursor.visible = false;
                }

                return;
            }

            var delta = mouse.delta.ReadValue() * _mouseDegreesPerPixel;
            Yaw = Mathf.Repeat(Yaw + delta.x, 360f);
            Pitch = _pitchLimits.Clamp(Pitch - delta.y);

            if (keyboard != null && keyboard.spaceKey.wasPressedThisFrame)
            {
                _jumpLatched = true; // a crouched jump stands up where it fits; the toggle follows (FollowSimulatedPosture)
            }

            if (keyboard != null && keyboard.qKey.wasPressedThisFrame)
            {
                ShoulderLeft = !ShoulderLeft;
            }

            if (keyboard != null && keyboard.leftAltKey.wasPressedThisFrame)
            {
                WalkToggled = !WalkToggled;
            }

            if (keyboard != null && (keyboard.cKey.wasPressedThisFrame || keyboard.leftCtrlKey.wasPressedThisFrame))
            {
                _posture.Toggle();
            }

            if (mouse.leftButton.wasPressedThisFrame)
            {
                _fireLatched = true;
            }
        }

        public PlayerInput Sample(Vector3 position, float dt)
        {
            var keyboard = Keyboard.current;
            var move = Vector2.zero;
            var buttons = PlayerButtons.None;
            if (keyboard != null && LookActive)
            {
                move.x = (keyboard.dKey.isPressed ? 1f : 0f) - (keyboard.aKey.isPressed ? 1f : 0f);
                move.y = (keyboard.wKey.isPressed ? 1f : 0f) - (keyboard.sKey.isPressed ? 1f : 0f);
                if (keyboard.leftShiftKey.isPressed)
                {
                    buttons |= PlayerButtons.Sprint;
                }
            }

            if (AimHeld)
            {
                buttons |= PlayerButtons.Aim;
            }

            if (WalkToggled)
            {
                buttons |= PlayerButtons.Walk;
            }

            if (_jumpLatched)
            {
                buttons |= PlayerButtons.Jump;
            }

            if (_fireLatched)
            {
                buttons |= PlayerButtons.Fire;
            }

            _jumpLatched = false;
            _fireLatched = false;
            return new PlayerInput
            {
                Move = move,
                Yaw = Yaw,
                Pitch = Pitch,
                Buttons = buttons,
                RequestedPosture = RequestedPosture,
            };
        }

        private void OnDisable()
        {
            AimHeld = false;
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }

        /// <summary>Keeps clicks on the IMGUI connect panel (top-left corner) from capturing the mouse.</summary>
        private static bool IsPointerOverImgui(Mouse mouse)
        {
            var p = mouse.position.ReadValue();
            return p.x < 340f && p.y > Screen.height - 240f;
        }
    }
}
