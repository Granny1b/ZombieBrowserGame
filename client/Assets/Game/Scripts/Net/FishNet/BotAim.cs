using Game.Net.Combat;
using UnityEngine;

namespace Game.Net.FishNet
{
    /// <summary>
    /// Bots only (split out of the Phase 2 debug fire in ADR 005 round 1). Before every tick is simulated it fills in the
    /// bot's weapon input (ADR 005 W3): a trigger press counted when the held trigger goes down, a fire mode per trigger
    /// spell (Auto, Auto, Burst, Semi in turn; a weapon without it keeps its own), a reload press when the magazine is
    /// empty and the reserve is not, and a switch to the next slot with ammo (finally the melee slot) when both are empty.
    /// While the trigger is held it turns the input's look to the torso of the nearest player it draws (keeping the world
    /// direction of the move), so the server's direction check sees the look the shot needs; after a tick that fired,
    /// it aims the shot exactly at that torso. Bots add no client-side spread: spread belongs to the server's weapon
    /// model (ADR 005 W6). No network traffic of its own.
    /// </summary>
    [RequireComponent(typeof(FishNetPredictedMotor))]
    public sealed class BotAim : MonoBehaviour
    {
        private FishNetPredictedMotor _motor;

        // The player the shot of this tick aims at (chosen before the tick is simulated).
        private FishNetPredictedMotor _target;

        // The weapon input the bot sends (absolute values and rolling counters, like the sampler's).
        private byte _slot;
        private bool _slotChosen;
        private byte _triggerSeq;
        private byte _reloadSeq;
        private bool _triggerWasHeld;
        private int _spells;
        private FireMode _mode = FireMode.Auto;

        /// <summary>
        /// Shots its weapon step fired that it did not send a request for: the eye's line to the target blocked by level
        /// geometry (an honest client does not shoot into a wall at a player behind it). The server's own step still
        /// produced them; without a request they do nothing.
        /// </summary>
        public int ShotsSkipped { get; private set; }

        /// <summary>
        /// Ticks the bot's held trigger was released before simulation: sprinting (the trigger would end the sprint),
        /// Jump pressed, vaulting, or the target's pitch outside the posture's limits.
        /// </summary>
        public int TriggerDrops { get; private set; }

        /// <summary>Reload presses and slot switches the bot asked for.</summary>
        public int Reloads { get; private set; }

        public int Switches { get; private set; }

        /// <summary>This process is a bot (<c>-bot</c>).</summary>
        public static bool IsBot => NetServices.Launch != null && NetServices.Launch.Mode == LaunchMode.Bot;

        private void Awake() => _motor = GetComponent<FishNetPredictedMotor>();

        /// <summary>
        /// Owner, bots only, before every tick is simulated: the weapon byte, and the look turned to the target while the
        /// trigger is held (or the trigger released when the shot would not be honest or valid, <see cref="TriggerDrops"/>).
        /// </summary>
        public PlayerInput PrepareInput(PlayerInput input)
        {
            _target = null;
            var state = _motor.State;
            if (input.Has(PlayerButtons.Trigger))
            {
                input = AimAtTarget(input, state);
            }

            var held = input.Has(PlayerButtons.Trigger);
            if (held && !_triggerWasHeld)
            {
                _triggerSeq = WeaponInput.NextSeq(_triggerSeq); // a press: what fires Semi and Burst, and swings
                _mode = (_spells++ % 4) switch { 2 => FireMode.Burst, 3 => FireMode.Semi, _ => FireMode.Auto };
            }

            _triggerWasHeld = held;
            PlanReloadAndSwitch(state, _motor.Loadout);
            input.Weapon = new WeaponInput
            {
                RequestedSlot = _slot,
                RequestedFireMode = _mode,
                TriggerSeq = _triggerSeq,
                ReloadSeq = _reloadSeq,
            }.Pack();
            return input;
        }

        private void PlanReloadAndSwitch(in MotorState state, in WeaponLoadout loadout)
        {
            if (!state.Armed)
            {
                return;
            }

            var weapon = state.Weapon;
            if (!_slotChosen)
            {
                _slot = weapon.Slot; // start where the spawn put us
                _slotChosen = true;
            }

            if (weapon.Phase != WeaponPhase.Ready || weapon.Slot != _slot || weapon.Magazine > 0)
            {
                return;
            }

            var active = loadout.Get(weapon.Slot);
            if (active.Settings.IsMelee)
            {
                return;
            }

            if (active.Reserve > 0)
            {
                if (WeaponInput.Pending(weapon.SeenReloadSeq, _reloadSeq) == 0)
                {
                    _reloadSeq = WeaponInput.NextSeq(_reloadSeq);
                    Reloads++;
                }

                return;
            }

            // Out of ammo for this weapon: the next slot that has some, else the melee weapon.
            for (var i = 1; i < 4; i++)
            {
                var next = (weapon.Slot + i) & 3;
                var slot = loadout.Get(next);
                if (slot.HasWeapon && (slot.Settings.IsMelee || slot.Magazine > 0 || slot.Reserve > 0))
                {
                    _slot = (byte)next;
                    Switches++;
                    return;
                }
            }
        }

        private PlayerInput AimAtTarget(PlayerInput input, in MotorState state)
        {
            var eye = HitboxLayout.Eye(state.Position, state.Posture);
            var target = NearestOtherPlayer(eye);
            if (target == null)
            {
                return input; // nothing drawn: fires along its look
            }

            AimMath.YawPitch(HitboxLayout.TorsoCentre(target.VisualPose) - eye, out var yaw, out var pitch);
            var limits = _motor.Settings.Pitch(state.Posture);
            // Not while sprinting (the trigger would end the sprint), vaulting (no shot in a vault tick, step S12), nor
            // with Jump pressed (turning the look would turn a vault probe away from the obstacle the bot runs at).
            if (input.Has(PlayerButtons.Sprint) || input.Has(PlayerButtons.Jump) || state.VaultTicksLeft > 0 ||
                !Mathf.Approximately(limits.Clamp(pitch), pitch))
            {
                TriggerDrops++;
                input.Buttons &= ~PlayerButtons.Trigger;
                return input;
            }

            // Same world move direction under the new facing.
            var move = Quaternion.Euler(0f, input.Yaw - yaw, 0f) * new Vector3(input.Move.x, 0f, input.Move.y);
            input.Move = new Vector2(move.x, move.z);
            input.Yaw = yaw;
            input.Pitch = pitch;
            _target = target;
            return input;
        }

        /// <summary>
        /// Owner, bots only, after a tick whose weapon step fired: the shot's direction from <paramref name="eye"/>, at the
        /// torso of the target chosen in <see cref="PrepareInput"/> (<paramref name="aimed"/>) or along <paramref name="look"/> when
        /// there is none. False (and counted as skipped) when the eye cannot see the target.
        /// </summary>
        public bool TryAim(Vector3 eye, Vector3 look, out Vector3 direction, out bool aimed)
        {
            var target = _target;
            _target = null;
            direction = look;
            aimed = false;
            if (target == null || !target.IsDrawn)
            {
                return true;
            }

            var toTarget = HitboxLayout.TorsoCentre(target.VisualPose) - eye;
            if (PhysicsLevelRaycaster.Instance.Raycast(eye, toTarget.normalized, toTarget.magnitude, out _))
            {
                ShotsSkipped++; // its eye cannot see the target: an honest client does not shoot
                return false;
            }

            direction = toTarget.normalized;
            aimed = true;
            return true;
        }

        private FishNetPredictedMotor NearestOtherPlayer(Vector3 origin)
        {
            FishNetPredictedMotor nearest = null;
            var best = NetInterest.PlayerViewDistance * NetInterest.PlayerViewDistance;
            foreach (var other in FishNetPredictedMotor.Spawned)
            {
                if (other == _motor || !other.IsDrawn)
                {
                    continue;
                }

                var distance = (other.VisualPosition - origin).sqrMagnitude;
                if (distance < best)
                {
                    best = distance;
                    nearest = other;
                }
            }

            return nearest;
        }
    }
}
