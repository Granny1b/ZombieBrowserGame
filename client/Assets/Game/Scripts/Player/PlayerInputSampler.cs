using System.Collections.Generic;
using Game.Net;
using Game.Net.Combat;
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
    /// the mouse turns while the cursor is locked, left mouse is the trigger, right mouse aims (held), Left Alt toggles
    /// walking, C toggles crouching (also Left Ctrl outside WebGL: in a browser Ctrl+W, Ctrl+T and Ctrl+digit close or
    /// switch the tab, ADR 005 W25). Weapons (ADR 005 W3, W25): R reloads, B cycles the fire modes the weapon supports,
    /// 1-4 pick the primary, secondary, sidearm and melee slot, the mouse wheel cycles the slots that hold a weapon;
    /// mouse buttons 4/5 are never bound (browser back/forward). Click into the game to lock the cursor, Escape to free it
    /// (for the connect panel). Mouse look is read every frame; a Jump pressed between two ticks is kept until the next
    /// tick reads it, and the trigger is latched (held at the tick or pressed at any time since the last one), so short
    /// presses are never lost. Trigger and reload presses are rolling 2-bit counters incremented in Update on every
    /// press (at most 3 ahead of what the predicted weapon state consumed, so they never wrap), and slot and fire mode
    /// are absolute values: a lost or repeated input can neither lose nor double a press. Toggles are sent as absolute
    /// states (<see cref="PlayerButtons.Walk"/> held, <see cref="PlayerInput.RequestedPosture"/>), never as edges, so a
    /// lost input cannot flip them.
    /// Everything that is input goes into <see cref="PlayerInput"/> (pitch, aim, walk, posture), and the camera rig reads
    /// the same values (<see cref="AimHeld"/>, <see cref="Pitch"/>). Only for the own picture: Q toggles
    /// <see cref="ShoulderLeft"/> and V looks the weapon over (never sent, ADR 003 D5, ADR 046 K6). Mouse sensitivity comes from the camera rig and the pitch limits from the movement
    /// definition (<see cref="SetLook"/>, every frame); without a rig the code defaults apply.
    /// </summary>
    public sealed class PlayerInputSampler : MonoBehaviour, IPlayerInputSource
    {
        private float _mouseDegreesPerPixel = ThirdPersonCameraSettings.Default.MouseDegreesPerPixel;
        private PitchLimits _pitchLimits = PlayerMotorSettings.Default.StandPitch;

        private bool _jumpLatched;
        private bool _triggerLatched;

        // Weapons (ADR 005 W3): absolute slot and fire mode, rolling press counters, and what the prediction consumed.
        private IPlayerMotorView _weapons;
        private byte _slot;
        private FireMode _mode;
        private byte _triggerSeq;
        private byte _reloadSeq;
        private byte _seenTriggerSeq;
        private byte _seenReloadSeq;

        /// <summary>Crouch on C only in a browser (ADR 005 W25); C or Left Ctrl elsewhere.</summary>
        private static readonly bool CtrlCrouches = Application.platform != RuntimePlatform.WebGLPlayer;

        /// <summary>Facing used for movement and the follow camera, degrees.</summary>
        public float Yaw { get; private set; }

        /// <summary>Camera pitch, degrees (positive looks down).</summary>
        public float Pitch { get; private set; } = 15f;

        public bool LookActive => Cursor.lockState == CursorLockMode.Locked && !ScreenOpen;

        /// <summary>
        /// A screen that needs the pointer is open (the inventory, the menu): the player can walk, but not look, shoot or press
        /// anything else, and a click does not capture the mouse.
        /// </summary>
        public static bool ScreenOpen => Screens.Count > 0;

        /// <summary>A text field has the keys: they are letters now, and nobody walks with them.</summary>
        public static bool Typing => Typers.Count > 0;

        /// <summary>
        /// True until the end of the frame in which the last field let go too. The Enter or Escape that ended the typing is
        /// still down then, and it belongs to the text: whoever closes a screen on Escape asks this first.
        /// </summary>
        public static bool TypedThisFrame => Typing || _typedFrame == Time.frameCount;

        /// <summary>WASD and Shift count: in the game, and with a screen open as long as nobody types.</summary>
        public bool WalksWithKeys => !Typing && (LookActive || ScreenOpen);

        private static readonly HashSet<object> Screens = new HashSet<object>();
        private static readonly HashSet<object> Typers = new HashSet<object>();
        private static int _closedFrame = -1; // the Escape that closed a screen does not free the mouse as well
        private static int _typedFrame = -1;

        /// <summary>
        /// Where the connect panel was drawn last, as IMGUI counts (y runs down); empty when it is not there. A click there is
        /// for the panel and does not capture the mouse. IMGUI draws after Update, so this is what the player saw and clicked on.
        /// </summary>
        public static Rect PanelArea { get; set; }

        /// <param name="mouse">As the mouse counts: y runs up from the bottom of the picture.</param>
        public static bool IsOverPanel(Vector2 mouse, float screenHeight) =>
            PanelArea.Contains(new Vector2(mouse.x, screenHeight - mouse.y));

        /// <summary>Each screen speaks for itself only: one that closes does not give the mouse back under another.</summary>
        public static void SetScreen(object screen, bool open)
        {
            if (open)
            {
                Screens.Add(screen);
            }
            else if (Screens.Remove(screen))
            {
                _closedFrame = Time.frameCount;
            }
        }

        /// <summary>Each text field speaks for itself only, like the screens.</summary>
        public static void SetTyping(object owner, bool typing)
        {
            if (typing)
            {
                Typers.Add(owner);
            }
            else if (Typers.Remove(owner))
            {
                _typedFrame = Time.frameCount;
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        public static void CloseScreens()
        {
            Screens.Clear();
            Typers.Clear();
            _closedFrame = _typedFrame = -1;
            PanelArea = default;
        }

        /// <summary>
        /// The browser itself frees the mouse on Escape. Unity would keep saying Locked until the next click; this way it says
        /// None at once, like on a desktop, and the pause menu sees it.
        /// </summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void FollowTheBrowsersMouse()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            WebGLInput.stickyCursorLock = false;
#endif
        }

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

        /// <summary>The slot the input asks for (1-4, the wheel), the fire mode (B) and the press counters.</summary>
        public WeaponInput Weapon => new WeaponInput
        {
            Trigger = TriggerHeld || _triggerLatched,
            RequestedSlot = _slot,
            RequestedFireMode = _mode,
            TriggerSeq = _triggerSeq,
            ReloadSeq = _reloadSeq,
        };

        /// <summary>Left mouse held while the mouse is captured.</summary>
        public bool TriggerHeld { get; private set; }

        /// <summary>
        /// The owner's motor (its predicted weapon state and loadout): the sampler starts at the spawned slot and fire mode
        /// and press counters, so the first input changes nothing, and asks it which slots and modes exist.
        /// </summary>
        public void SetWeapons(IPlayerMotorView view)
        {
            _weapons = view;
            var weapon = view != null ? view.State.Weapon : default;
            _slot = weapon.Slot;
            _mode = weapon.Mode;
            _triggerSeq = _seenTriggerSeq = weapon.SeenTriggerSeq;
            _reloadSeq = _seenReloadSeq = weapon.SeenReloadSeq;
        }

        /// <summary>The newest predicted weapon state: the presses it consumed bound how many more may be queued.</summary>
        public void FollowSimulatedWeapon(in WeaponState weapon)
        {
            _seenTriggerSeq = weapon.SeenTriggerSeq;
            _seenReloadSeq = weapon.SeenReloadSeq;
        }

        /// <summary>V went down in this frame: look the weapon over (<see cref="WeaponInspect"/>). Client-only, never sent.</summary>
        public bool InspectPressed => _inspectFrame == Time.frameCount;

        private int _inspectFrame = -1;

        /// <summary>One more press on a 2-bit counter, unless 3 are already waiting (a 4th would wrap to none).</summary>
        public static byte Press(byte seq, byte seen) => WeaponInput.Pending(seen, seq) < 3 ? WeaponInput.NextSeq(seq) : seq;

        /// <summary>The wheel changes the zoom and not the weapon: the player looks through a scope. Set by the camera rig.</summary>
        public bool WheelZooms { get; set; }

        /// <summary>Steps the wheel was turned while <see cref="WheelZooms"/>, up is closer. Taken by the camera rig.</summary>
        public int TakeZoomSteps()
        {
            var steps = _zoomSteps;
            _zoomSteps = 0;
            return steps;
        }

        private int _zoomSteps;

        /// <summary>
        /// Mouse look tuning, set by the camera rig every frame: degrees per pixel (already scaled for the zoom) and the
        /// pitch limits of the player's posture (from the movement definition; the server clamps to the same values).
        /// </summary>
        /// <param name="invert">The player's setting: the mouse away from the player looks down.</param>
        public void SetLook(float degreesPerPixel, PitchLimits pitchLimits, bool invert = false)
        {
            _mouseDegreesPerPixel = degreesPerPixel;
            _invert = invert;
            _pitchLimits = pitchLimits;
            Pitch = _pitchLimits.Clamp(Pitch);
        }

        private bool _invert;

        /// <summary>What the pitch (positive = down) gets from the mouse, which counts away from the player as positive.</summary>
        public static float PitchFrom(float mouseUp, bool invert) => invert ? mouseUp : -mouseUp;

        private bool _waitLeft = true;
        private bool _waitRight = true;

        private void Update()
        {
            var keyboard = Keyboard.current;
            var mouse = Mouse.current;

            if (!ScreenOpen && _closedFrame != Time.frameCount && keyboard != null && keyboard.escapeKey.wasPressedThisFrame)
            {
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
            }

            if (mouse == null)
            {
                AimHeld = false;
                TriggerHeld = false;
                return;
            }

            // A button that went down on a screen, or to capture the mouse, is not the trigger: it has to come up first.
            _waitLeft = !LookActive || _waitLeft && mouse.leftButton.isPressed && !mouse.leftButton.wasPressedThisFrame;
            _waitRight = !LookActive || _waitRight && mouse.rightButton.isPressed && !mouse.rightButton.wasPressedThisFrame;
            AimHeld = !_waitRight && mouse.rightButton.isPressed;
            TriggerHeld = !_waitLeft && mouse.leftButton.isPressed;
            if (!LookActive)
            {
                // The first click only captures the mouse (browsers require a click for pointer lock).
                if (!ScreenOpen && mouse.leftButton.wasPressedThisFrame && !IsOverPanel(mouse.position.ReadValue(), Screen.height))
                {
                    Cursor.lockState = CursorLockMode.Locked;
                    Cursor.visible = false;
                }

                return;
            }

            var delta = mouse.delta.ReadValue() * (_mouseDegreesPerPixel * MouseScale());
            Yaw = Mathf.Repeat(Yaw + delta.x, 360f);
            Pitch = _pitchLimits.Clamp(Pitch + PitchFrom(delta.y, _invert));

            if (keyboard != null && keyboard.spaceKey.wasPressedThisFrame)
            {
                _jumpLatched = true; // a crouched jump stands up where it fits; the toggle follows (FollowSimulatedPosture)
            }

            if (keyboard != null && keyboard.qKey.wasPressedThisFrame)
            {
                ShoulderLeft = !ShoulderLeft;
            }

            if (keyboard != null && keyboard.vKey.wasPressedThisFrame)
            {
                _inspectFrame = Time.frameCount;
            }

            if (keyboard != null && keyboard.leftAltKey.wasPressedThisFrame)
            {
                WalkToggled = !WalkToggled;
            }

            if (keyboard != null && (keyboard.cKey.wasPressedThisFrame || CtrlCrouches && keyboard.leftCtrlKey.wasPressedThisFrame))
            {
                _posture.Toggle();
            }

            if (mouse.leftButton.wasPressedThisFrame)
            {
                _triggerLatched = true;
                _triggerSeq = Press(_triggerSeq, _seenTriggerSeq);
            }

            UpdateWeaponKeys(keyboard, mouse);
        }

#if UNITY_WEBGL && !UNITY_EDITOR
        // The engine counts the mouse in points of the picture, and on screens with a high density our page changes those with
        // the size of the window. The view must turn the same in every window.
        [System.Runtime.InteropServices.DllImport("__Internal")]
        private static extern float ZgzMouseScale();

        private static float MouseScale() => ZgzMouseScale();
#else
        private static float MouseScale() => 1f;
#endif

        private void UpdateWeaponKeys(Keyboard keyboard, Mouse mouse)
        {
            var loadout = _weapons != null ? _weapons.Loadout : default;
            if (keyboard != null)
            {
                if (keyboard.rKey.wasPressedThisFrame)
                {
                    _reloadSeq = Press(_reloadSeq, _seenReloadSeq);
                }

                if (keyboard.bKey.wasPressedThisFrame && loadout.Has(_slot))
                {
                    var settings = loadout.Get(_slot).Settings;
                    var current = settings.Supports(_mode) ? _mode : _weapons.State.Weapon.Mode;
                    _mode = settings.NextFireMode(current);
                }

                SelectSlot(keyboard.digit1Key.wasPressedThisFrame, 0, loadout);
                SelectSlot(keyboard.digit2Key.wasPressedThisFrame, 1, loadout);
                SelectSlot(keyboard.digit3Key.wasPressedThisFrame, 2, loadout);
                SelectSlot(keyboard.digit4Key.wasPressedThisFrame, 3, loadout);
            }

            // Nothing in the hands (thrown away, or the first weapon was just picked up): the best one left comes out.
            if (_weapons != null && loadout.Armed && !loadout.Has(_slot) && !loadout.Has(_weapons.State.Weapon.Slot))
            {
                for (var slot = 0; slot < 4; slot++)
                {
                    if (loadout.Has(slot))
                    {
                        _slot = (byte)slot;
                        break;
                    }
                }
            }

            var wheel = mouse.scroll.ReadValue().y;
            if (WheelZooms)
            {
                _zoomSteps += wheel > 0f ? 1 : wheel < 0f ? -1 : 0;
            }
            else if (wheel != 0f && loadout.Armed)
            {
                _slot = (byte)loadout.CycleSlot(_slot, wheel < 0f ? 1 : -1); // wheel down: next slot
            }
        }

        private void SelectSlot(bool pressed, int slot, in WeaponLoadout loadout)
        {
            if (pressed && loadout.Has(slot))
            {
                _slot = (byte)slot;
            }
        }

        public PlayerInput Sample(Vector3 position, float dt)
        {
            var keyboard = Keyboard.current;
            var move = Vector2.zero;
            var buttons = PlayerButtons.None;
            if (keyboard != null && WalksWithKeys)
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

            var weapon = Weapon;
            if (weapon.Trigger)
            {
                buttons |= PlayerButtons.Trigger;
            }

            _jumpLatched = false;
            _triggerLatched = false;
            return new PlayerInput
            {
                Move = move,
                Yaw = Yaw,
                Pitch = Pitch,
                Buttons = buttons,
                RequestedPosture = RequestedPosture,
                Weapon = weapon.Pack(),
            };
        }

        private void OnDisable()
        {
            AimHeld = false;
            TriggerHeld = false;
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }
    }
}
