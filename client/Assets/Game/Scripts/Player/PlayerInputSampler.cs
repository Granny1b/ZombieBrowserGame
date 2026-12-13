using Game.Net;
using UnityEngine;
using UnityEngine.InputSystem;
using PlayerInput = Game.Net.PlayerInput; // not UnityEngine.InputSystem.PlayerInput

namespace Game.Player
{
    /// <summary>
    /// Keyboard and mouse input of the local player (Input System only). WASD moves, Shift sprints, Space jumps,
    /// the mouse turns while the cursor is locked, left mouse fires. Click into the game to lock the cursor,
    /// Escape to free it (for the connect panel). Mouse look is read every frame; buttons pressed between two
    /// ticks are kept until the next tick reads them, so short presses are never lost.
    /// Camera-only state (not in <see cref="PlayerInput"/>): right mouse held = <see cref="AimHeld"/> (round 3 adds Aim
    /// to the input), Q toggles <see cref="ShoulderLeft"/> (never sent, ADR 003 D5). Sensitivity and pitch limits come
    /// from the camera rig (<see cref="SetLook"/>, from <see cref="ThirdPersonCameraDefinition"/>, scaled while aiming);
    /// without a rig the code defaults apply.
    /// </summary>
    public sealed class PlayerInputSampler : MonoBehaviour, IPlayerInputSource
    {
        private float _mouseDegreesPerPixel = ThirdPersonCameraSettings.Default.MouseDegreesPerPixel;
        private float _minPitch = ThirdPersonCameraSettings.Default.MinPitch;
        private float _maxPitch = ThirdPersonCameraSettings.Default.MaxPitch;

        private bool _jumpLatched;
        private bool _fireLatched;

        /// <summary>Facing used for movement and the follow camera, degrees.</summary>
        public float Yaw { get; private set; }

        /// <summary>Camera pitch, degrees (positive looks down).</summary>
        public float Pitch { get; private set; } = 15f;

        public bool LookActive => Cursor.lockState == CursorLockMode.Locked;

        /// <summary>Right mouse held while the mouse is captured. Camera zoom only in this round; not sent.</summary>
        public bool AimHeld { get; private set; }

        /// <summary>Over the left shoulder (Q toggles). Client-only camera choice; never sent.</summary>
        public bool ShoulderLeft { get; private set; }

        public void SetYaw(float yaw) => Yaw = yaw;

        /// <summary>Mouse look tuning, set by the camera rig every frame (degrees per pixel already scaled for the zoom).</summary>
        public void SetLook(float degreesPerPixel, float minPitch, float maxPitch)
        {
            _mouseDegreesPerPixel = degreesPerPixel;
            _minPitch = minPitch;
            _maxPitch = Mathf.Max(minPitch, maxPitch);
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
            Pitch = Mathf.Clamp(Pitch - delta.y, _minPitch, _maxPitch);

            if (keyboard != null && keyboard.spaceKey.wasPressedThisFrame)
            {
                _jumpLatched = true;
            }

            if (keyboard != null && keyboard.qKey.wasPressedThisFrame)
            {
                ShoulderLeft = !ShoulderLeft;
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
            return new PlayerInput { Move = move, Yaw = Yaw, Buttons = buttons };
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
