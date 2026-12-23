using Game.Inventory;
using Game.Net.Combat;
using Game.Player;
using UnityEngine;

namespace Game.Net.FishNet
{
    /// <summary>Something a bot does instead of walking around and fighting (a mission, ADR 013).</summary>
    public interface IBotErrand
    {
        /// <summary>It may pick things up now.</summary>
        bool MayLoot { get; }

        PlayerInput Plan(PlayerInput input, Vector3 feet, Vector3 eye);
    }

    /// <summary>
    /// Bots only (split out of the Phase 2 debug fire in ADR 005 round 1; combat behaviour in round 2). Before every tick
    /// is simulated it picks the nearest living player it draws, measures whether its eye can see that player's torso and
    /// whether the look can turn onto it, and lets <see cref="BotCombat"/> (pure, Game.Player) decide the weapon byte and
    /// the trigger: held-trigger bursts at a visible target in range, presses for Semi/Burst/melee, a fire mode per spell,
    /// reload at empty, slot switches (every few spells, to melee within 2 m, out of ammo), a forced slot with
    /// <c>-botWeapon</c>. While the trigger is held it turns the input's look to the target's torso (keeping the world
    /// direction of the move); with a melee weapon it runs at a target within <see cref="MeleeChaseRange"/>. The trigger is
    /// held back before the tick when the shot could not be honest (round 1 leftover: it used to skip the request after
    /// the step had already fired), so every shot the step fires gets a request: at the torso when it was aimed, else
    /// along the look. No client-side spread (spread is the server's, ADR 005 W6). Counters live in <see cref="Totals"/>,
    /// so they survive respawns (a respawn is a fresh player object). No network traffic of its own.
    /// </summary>
    [RequireComponent(typeof(FishNetPredictedMotor))]
    public sealed class BotAim : MonoBehaviour
    {
        /// <summary>With a melee weapon in hand the bot runs at a visible target closer than this, metres.</summary>
        public const float MeleeChaseRange = 25f;

        /// <summary>This process's bot counters (one bot per process), kept across respawns.</summary>
        public static readonly BotCombatStats Totals = new BotCombatStats();

        /// <summary>Shots whose target could not be seen from the eye when the step fired them (sent along the look).</summary>
        public static int ShotsUnaimed { get; private set; }

        /// <summary>Server hit confirms, head hits and kills this bot got; damage notices and deaths it took; respawns.</summary>
        public static int HitConfirms { get; private set; }

        public static int HeadHits { get; private set; }
        public static int Kills { get; private set; }
        public static int DamageTaken { get; private set; }
        public static int Deaths { get; private set; }
        public static int Spawns { get; private set; }

        private static bool _subscribed;
        private static BotLooter _looter;

        /// <summary>Null = an ordinary bot.</summary>
        public static IBotErrand Errand { get; set; }

        private FishNetPredictedMotor _motor;
        private BotCombat _combat;
        private BotSniper _sniper; // -botSniper

        // The player the shot of this tick aims at (chosen before the tick is simulated).
        private FishNetPredictedMotor _target;

        // Or the zombie part it aims at (ADR 006): nearer than any player. The part changes every ZombiePartTicks.
        private const uint ZombiePartTicks = 60;
        private bool _targetsZombie;
        private int _zombiePart;

        // The weapon byte of the last tick: kept while a use runs (ADR 023 Q1).
        private byte _lastWeapon;

        /// <summary>This process is a bot (<c>-bot</c>).</summary>
        public static bool IsBot => NetServices.Launch != null && NetServices.Launch.Mode == LaunchMode.Bot;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Totals.Spells = Totals.Presses = Totals.Reloads = Totals.Switches = 0;
            Totals.MeleeSwitches = Totals.TriggerDrops = Totals.EngagedTicks = 0;
            ShotsUnaimed = HitConfirms = HeadHits = Kills = DamageTaken = Deaths = Spawns = 0;
            _subscribed = false;
            _looter = null;
            Errand = null;
        }

        private void Awake()
        {
            _motor = GetComponent<FishNetPredictedMotor>();
            _sniper = BotSniper.ForThisBot(_motor);
        }

        /// <summary>
        /// A bot with an errand, and <c>-bot -strafe</c>: the M6 shooting target. It never fires, switches or chases (review finding on round 2:
        /// combat planning had made the target fight back); the input source's strafing passes through.
        /// </summary>
        public static bool IsPassiveTarget => NetServices.Launch != null && NetServices.Launch.Strafe || Errand != null;

        /// <summary>The bot's own player spawned (first spawn or a respawn): fresh decisions, totals kept.</summary>
        public void OnOwnerSpawned(int seed, int forcedSlot)
        {
            _combat = new BotCombat(seed, forcedSlot, Totals, IsPassiveTarget);
            // One per process, like the inventory it watches.
            if ((_looter == null || _looter.Content != ItemContent.Active) && ItemContent.Active != null &&
                !InventoryLaunchOptions.Parse(System.Environment.GetCommandLineArgs()).BotsIgnoreLoot)
            {
                _looter = new BotLooter(ClientInventory.Local, ItemContent.Active, seed);
            }

            Spawns++;
            if (!_subscribed)
            {
                _subscribed = true;
                ClientCombatEvents.HitConfirmed += info =>
                {
                    HitConfirms++;
                    if (info.Region == HitboxRegion.Head) HeadHits++;
                    if (info.Killed) Kills++;
                };
                ClientCombatEvents.Damaged += _ => DamageTaken++;
                ClientCombatEvents.LocalDied += _ => Deaths++;
            }
        }

        /// <summary>
        /// Owner, bots only, before every tick is simulated: the weapon byte and the trigger (<see cref="BotCombat"/>), the
        /// look turned to the target while the trigger is held, the run at a target with a melee weapon.
        /// </summary>
        public PlayerInput PrepareInput(PlayerInput input)
        {
            _target = null;
            _targetsZombie = false;
            var state = _motor.State;
            _combat ??= new BotCombat(_motor.ObjectId, -1, Totals, IsPassiveTarget);
            if (_combat.Passive)
            {
                if (Errand != null && !_motor.IsDeadView)
                {
                    var bodyEye = HitboxLayout.Eye(state.Position, state.Posture);
                    input = Errand.Plan(input, state.Position, bodyEye);
                    if (_looter != null && Errand.MayLoot)
                    {
                        BotLooter.WeaponBusy = IsWeaponBusy(state);
                        input = _looter.Plan(input, state.Position, bodyEye, state.Weapon.Slot, Time.time);
                    }
                }

                return HoldWhileUsing(_combat.Plan(input, state, _motor.Loadout, default)); // no target, no aim, no chase
            }

            var eye = HitboxLayout.Eye(state.Position, state.Posture);
            if (_looter != null && !_motor.IsDeadView && state.VaultTicksLeft == 0)
            {
                BotLooter.WeaponBusy = IsWeaponBusy(state);
                input = _looter.Plan(input, state.Position, eye, state.Weapon.Slot, Time.time);
            }

            var target = _sniper != null ? _sniper.Look(ref input, eye) : NearestOtherPlayer(eye);
            var info = default(BotTarget);
            var yaw = 0f;
            var pitch = 0f;
            var aimPoint = target != null ? HitboxLayout.TorsoCentre(target.VisualPose) : Vector3.zero;
            var crowd = _sniper != null && _sniper.IsBusy ? null : CrowdServices.View;
            _zombiePart = (int)(_motor.TimeManager.LocalTick / ZombiePartTicks) * 5 + _motor.ObjectId;
            var zombie = crowd != null && crowd.TryGetBotTarget(eye, _zombiePart, out var zombiePoint) &&
                         (target == null || (zombiePoint - eye).sqrMagnitude < (aimPoint - eye).sqrMagnitude);
            if (zombie)
            {
                crowd.TryGetBotTarget(eye, _zombiePart, out aimPoint);
                target = null;
            }

            if (target != null || zombie)
            {
                var toTarget = aimPoint - eye;
                AimMath.YawPitch(toTarget, out yaw, out pitch);
                var limits = _motor.Settings.Pitch(state.Posture);
                info = new BotTarget
                {
                    Exists = true,
                    Distance = toTarget.magnitude,
                    Visible = !PhysicsLevelRaycaster.Instance.Raycast(eye, toTarget.normalized, toTarget.magnitude, out _),
                    CanAim = !input.Has(PlayerButtons.Sprint) && !input.Has(PlayerButtons.Jump) && state.VaultTicksLeft == 0 &&
                             Mathf.Approximately(limits.Clamp(pitch), pitch),
                };
            }

            var armed = state.Armed;
            var melee = armed && _motor.Loadout.Get(state.Weapon.Slot).Settings.IsMelee;
            if (melee && info.Exists && info.Visible && info.Distance < MeleeChaseRange && state.VaultTicksLeft == 0)
            {
                // Run at it (no sprint: the swing's trigger would end it anyway), facing it.
                input.Buttons &= ~(PlayerButtons.Sprint | PlayerButtons.Jump);
                input.Move = Vector2.up;
                input.Yaw = yaw;
                info.CanAim = Mathf.Approximately(_motor.Settings.Pitch(state.Posture).Clamp(pitch), pitch);
            }

            input = HoldWhileUsing(_combat.Plan(input, state, _motor.Loadout, info));
            if ((target != null || zombie) && input.Has(PlayerButtons.Trigger))
            {
                // Same world move direction under the new facing.
                var move = Quaternion.Euler(0f, input.Yaw - yaw, 0f) * new Vector3(input.Move.x, 0f, input.Move.y);
                input.Move = new Vector2(move.x, move.z);
                input.Yaw = yaw;
                input.Pitch = pitch;
                _target = target;
                _targetsZombie = zombie;
            }

            return input;
        }

        // A reload or switch that runs would cancel a use started now (ADR 023 Q1).
        private static bool IsWeaponBusy(in MotorState state) =>
            state.Armed && (state.Weapon.Phase == WeaponPhase.Reloading || state.Weapon.Phase == WeaponPhase.Switching);

        /// <summary>
        /// While the bot uses a bandage, medkit, food or water (ADR 023 Q1), firing, a reload press or a slot switch would
        /// cancel the use: the trigger is let go and last tick's weapon byte is sent again.
        /// </summary>
        private PlayerInput HoldWhileUsing(PlayerInput input)
        {
            if (BotLooter.HoldsFire)
            {
                input.Buttons &= ~PlayerButtons.Trigger;
                input.Weapon = _lastWeapon;
            }

            _lastWeapon = input.Weapon;
            return input;
        }

        /// <summary>
        /// Owner, bots only, after a tick whose weapon step fired: the shot's direction from <paramref name="eye"/>: at the
        /// torso of the target chosen in <see cref="PrepareInput"/> (<paramref name="aimed"/>), else along
        /// <paramref name="look"/>. Never refuses a shot the step fired: a target the eye cannot see any more gets the shot
        /// along the look (counted in <see cref="ShotsUnaimed"/>).
        /// </summary>
        public Vector3 Aim(Vector3 eye, Vector3 look, out bool aimed)
        {
            var target = _target;
            var zombie = _targetsZombie;
            _target = null;
            _targetsZombie = false;
            aimed = false;
            var aimPoint = Vector3.zero;
            if (zombie ? CrowdServices.View == null || !CrowdServices.View.TryGetBotTarget(eye, _zombiePart, out aimPoint)
                    : target == null || !target.IsDrawn)
            {
                return look;
            }

            var toTarget = (zombie ? aimPoint : HitboxLayout.TorsoCentre(target.VisualPose)) - eye;
            if (PhysicsLevelRaycaster.Instance.Raycast(eye, toTarget.normalized, toTarget.magnitude, out _))
            {
                ShotsUnaimed++;
                return look;
            }

            aimed = true;
            _sniper?.OnShot(toTarget.magnitude);
            return toTarget.normalized;
        }

        private FishNetPredictedMotor NearestOtherPlayer(Vector3 origin)
        {
            FishNetPredictedMotor nearest = null;
            var best = NetInterest.PlayerViewDistance * NetInterest.PlayerViewDistance;
            foreach (var other in FishNetPredictedMotor.Spawned)
            {
                if (other == _motor || !other.IsDrawn || other.IsDeadView)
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
