using System;
using System.Collections.Generic;
using Game.Net;
using Game.Net.Combat;
using Game.Player;
using Game.Weapons;
using UnityEditor;
using UnityEngine;

namespace Game.DevTools.AnimationReview
{
    /// <summary>What the player does at one moment of a scenario.</summary>
    public struct ReviewMoment
    {
        public CharacterAnimInput Body;
        public WeaponAnimInput Weapon;
        public bool Shot;

        /// <summary>The next weapon of the catalog is in the hands (a switch).</summary>
        public bool OtherWeapon;

        /// <summary>The weapon moves fast on purpose (a strike).</summary>
        public bool Strike;

        /// <summary>Metres the feet are above the ground.</summary>
        public float Height;

        /// <summary>Metres to a wall straight ahead, 0 = none.</summary>
        public float Wall;

        /// <summary>1..2 = this far + 1 through looking the weapon over, 0 = not.</summary>
        public float Inspect;
    }

    /// <summary>
    /// One animation of one weapon to review: the input the game would give, over time, with the weapon's own timings and the
    /// simulation's 30 Hz phase clock. <see cref="All"/> is the coverage of the animation quality standard.
    /// </summary>
    public sealed partial class ReviewScenario
    {
        private const float Tick = 1f / 30f;
        private static readonly PlayerMotorSettings Motor = PlayerMotorSettings.Default;

        public string Name;

        /// <summary>Seconds recorded, after the pose has settled.</summary>
        public float Seconds = 2f;

        /// <summary>A still pose whose body clip must loop cleanly.</summary>
        public bool Loops;

        public bool Moves;

        /// <summary>Moments shown in the contact sheets, 0..1 of <see cref="Seconds"/>.</summary>
        public float[] Keys = { 0f, 0.07f, 0.15f, 0.24f, 0.34f, 0.45f }; // uneven, so a stride is not cut at the same moment

        /// <summary>Moments are absolute: t runs from before 0 (settling) to <see cref="Seconds"/>.</summary>
        public Func<float, ReviewMoment> At;

        public static List<ReviewScenario> All(WeaponDefinition weapon, WeaponDefinition other)
        {
            var list = new List<ReviewScenario>();
            void Add(string name, float seconds, Func<float, ReviewMoment> at, float[] keys = null, bool loops = false, bool moves = false)
            {
                var s = new ReviewScenario { Name = name, Seconds = seconds, At = at, Loops = loops, Moves = moves };
                s.Keys = keys ?? s.Keys;
                list.Add(s);
            }

            float walk = Motor.WalkSpeed, run = Motor.RunSpeed, sprint = Motor.SprintSpeed, crouch = Motor.CrouchSpeed;
            const float back = 0.75f, aimed = 0.6f;
            var still = new[] { 0f, 0.5f };
            Add("idle", 6f, t => Body(), still, loops: true);
            Add("aim_idle", 6f, t => Aim(Body()), still, loops: true);
            Add("crouch_idle", 6f, t => Body(crouch: true), still, loops: true);
            Add("crouch_aim", 3f, t => Aim(Body(crouch: true)), still, loops: true);
            Add("walk_forward", 2.4f, t => Body(0f, walk), moves: true);
            Add("walk_backward", 2.4f, t => Body(0f, -walk * back), moves: true);
            Add("strafe_left", 2f, t => Body(-run * back, 0f), moves: true);
            Add("strafe_right", 2f, t => Body(run * back, 0f), moves: true);
            Add("run", 2f, t => Body(0f, run), moves: true);
            Add("run_backward", 2f, t => Body(0f, -run * back), moves: true);
            Add("sprint", 2f, t => Sprint(sprint), moves: true);
            Add("aim_walk", 2.4f, t => Aim(Body(0f, run * aimed)), moves: true);
            Add("aim_strafe", 2.4f, t => Aim(Body(-run * back * aimed, 0f)), moves: true);
            Add("crouch_walk", 2.4f, t => Body(0f, crouch, true), moves: true);
            Add("crouch_strafe", 2.4f, t => Body(crouch * back, 0f, true), moves: true);
            var slow = walk * aimed * back; // the Walk key and aiming
            Add("aim_step_left", 2.4f, t => Aim(Body(-slow, 0f)), moves: true);
            Add("aim_step_right", 2.4f, t => Aim(Body(slow, 0f)), moves: true);
            Add("aim_step_back", 2.4f, t => Aim(Body(0f, -slow)), moves: true);
            Add("crouch_aim_step_left", 2.4f, t => Aim(Body(-crouch * aimed * back, 0f, true)), moves: true);
            Add("crouch_aim_step_back", 2.4f, t => Aim(Body(0f, -crouch * aimed * back, true)), moves: true);
            Add("look_up_down", 4f, t => Pitched(Body(), Sweep(t / 4f)), new[] { 0f, 0.125f, 0.25f, 0.5f, 0.625f, 0.75f });
            Add("aim_look_up_down", 4f, t => Pitched(Aim(Body()), Sweep(t / 4f)), new[] { 0f, 0.125f, 0.25f, 0.5f, 0.625f, 0.75f });
            Add("aim_in_out", 1.6f, t => t > 0.2f && t < 0.9f ? Aim(Body()) : Body(), new[] { 0.1f, 0.15f, 0.2f, 0.5f, 0.6f, 0.65f });
            Add("start_run_sprint_stop", 4f, t =>
                t < 0.3f ? Body() : t < 1.3f ? Body(0f, run) : t < 2.5f ? Sprint(sprint) : t < 3.2f ? Body(0f, run) : Body(),
                new[] { 0.05f, 0.12f, 0.35f, 0.5f, 0.65f, 0.85f }, moves: true);
            Add("crouch_stand", 2f, t => Body(crouch: t > 0.3f && t < 1.2f), new[] { 0.1f, 0.2f, 0.3f, 0.5f, 0.65f, 0.75f });
            Add("equip", weapon.EquipMs / 1000f + 0.3f, t =>
            {
                var m = Stage(Body(), WeaponPhase.Switching, t, 0f, (WeaponState.StageEquip, weapon.EquipMs));
                if (t < -1e-4f)
                {
                    m.OtherWeapon = true; // the old weapon was just put away
                    m.Weapon.Phase = WeaponPhase.Switching;
                    m.Weapon.Stage = WeaponState.StageHolster;
                    m.Weapon.StageSecondsLeft = 0f;
                }

                return m;
            }, Spread(6));
            Add("unequip", weapon.HolsterMs / 1000f, t => Stage(Body(), WeaponPhase.Switching, t, 0f,
                (WeaponState.StageHolster, weapon.HolsterMs)), Spread(6));
            Add("switch_weapon", (weapon.HolsterMs + other.EquipMs) / 1000f + 0.4f, t =>
            {
                var m = Stage(Body(), WeaponPhase.Switching, t, 0.1f, (WeaponState.StageHolster, weapon.HolsterMs),
                    (WeaponState.StageEquip, other.EquipMs));
                m.OtherWeapon = m.Weapon.Stage == WeaponState.StageEquip && m.Weapon.Phase == WeaponPhase.Switching || t > 0.1f + (weapon.HolsterMs + 0.5f * other.EquipMs) / 1000f;
                return m;
            }, Spread(6));
            // Up to a wall and away again, close enough for the whole fold.
            float Near(float t) => 2.2f - 1.25f * Mathf.SmoothStep(0f, 1f, t / 1.2f) + 1.25f * Mathf.SmoothStep(0f, 1f, (t - 1.8f) / 1.2f);
            ReviewMoment Before(ReviewMoment m, float t)
            {
                m.Wall = Near(t);
                return m;
            }

            var near = new[] { 0f, 0.2f, 0.3f, 0.5f, 0.75f, 0.85f };
            Add("wall", 3.4f, t => Before(Body(), t), near);
            Add("wall_aimed", 3.4f, t => Before(Aim(Body()), t), near);
            Add("wall_crouched", 3.4f, t => Before(Body(crouch: true), t), near);
            Add("wall_looking_up", 3.4f, t => Before(Pitched(Body(), 40f), t), near);
            var visuals = AssetDatabase.LoadAssetAtPath<WeaponVisualDefinition>("Assets/Game/Content/Weapons/WeaponVisuals.asset");
            var inspect = visuals.TryFindFeel(weapon.ModelId, WeaponHold.Rifle, out var feel) ? feel.InspectSeconds : 2f;
            ReviewMoment LookedOver(ReviewMoment m, float t, float until = 1f)
            {
                var through = (t - 0.1f) / inspect;
                m.Inspect = through >= 0f && through < until ? 1f + through : 0f;
                return m;
            }

            Add("inspect", inspect + 0.4f, t => LookedOver(Body(), t), Spread(6, 0.9f));
            Add("inspect_crouched", inspect + 0.4f, t => LookedOver(Body(crouch: true), t), Spread(6, 0.9f));
            Add("inspect_broken_off", 2.6f, t => t < 1.6f ? LookedOver(Body(), t, 0.5f) : LookedOver(Aim(Body()), t, 0f), Spread(6, 0.7f));
            if (weapon.IsMelee)
            {
                var swing = (weapon.WindupMs + weapon.ActiveMs + weapon.RecoveryMs) / 1000f;
                ReviewMoment Swing(ReviewMoment m, float t)
                {
                    m = Stage(m, WeaponPhase.Swing, t, 0.1f, (WeaponState.StageWindup, weapon.WindupMs),
                        (WeaponState.StageActive, weapon.ActiveMs), (WeaponState.StageRecovery, weapon.RecoveryMs));
                    m.Strike = m.Weapon.Phase == WeaponPhase.Swing;
                    return m;
                }

                var windup = weapon.WindupMs / 1000f;
                var strike = System.Array.ConvertAll(new[] { 0.1f, 0.1f + windup * 0.9f, 0.15f + windup, 0.2f + windup, 0.35f + windup, 0.1f + swing }, x => x / (swing + 0.5f));
                Add("swing", swing + 0.5f, t => Swing(Body(), t), strike);
                Add("swing_running", swing + 0.5f, t => Swing(Body(0f, run), t), strike, moves: true);
                Add("swing_crouched", swing + 0.5f, t => Swing(Body(crouch: true), t), strike);
                Add("swing_looking_down", swing + 0.5f, t => Swing(Pitched(Body(), -35f), t), strike);
                Add("swing_looking_up", swing + 0.5f, t => Swing(Pitched(Body(), 30f), t), strike);
                return list;
            }

            var interval = Mathf.Ceil(60f / weapon.Rpm / Tick - 0.01f) * Tick;
            var shots = Mathf.Max(2f * interval, 1.2f);
            ReviewMoment Fire(ReviewMoment m, float t)
            {
                m.Shot = t >= 0.1f && t < shots && Mathf.Repeat(t - 0.1f + 1e-4f, interval) < 1f / 60f - 1e-3f;
                return m;
            }

            var fireKeys = new[] { 0f, 0.1f + 1f / 60f, 0.15f, 0.1f + Mathf.Min(interval, 0.6f) * 0.5f, shots, shots + 0.4f };
            for (var i = 0; i < fireKeys.Length; i++)
            {
                fireKeys[i] /= shots + 0.8f;
            }

            Add("fire", shots + 0.8f, t => Fire(Body(), t), fireKeys);
            Add("fire_aimed", shots + 0.8f, t => Fire(Aim(Body()), t), fireKeys);
            Add("fire_running", shots + 0.8f, t => Fire(Body(0f, run), t), fireKeys, moves: true);
            Add("fire_crouched", shots + 0.8f, t => Fire(Aim(Body(crouch: true)), t), fireKeys);
            if (weapon.Rpm > 500)
            {
                // Its burst: a shot every two ticks, each before the kick of the last one is over.
                Add("fire_fast", 1.4f, t =>
                {
                    var m = Aim(Body());
                    m.Shot = t >= 0.1f && t < 0.8f && Mathf.Repeat(t - 0.1f + 1e-4f, 2f * Tick) < 1f / 60f - 1e-3f;
                    return m;
                }, new[] { 0.05f, 0.09f, 0.13f, 0.3f, 0.58f, 0.7f });
            }

            Add("wall_fire", 1.6f, t =>
            {
                var m = Body();
                m.Wall = 1f;
                m.Shot = t >= 0.3f && t < 0.3f + 1f / 60f - 1e-3f;
                return m;
            }, new[] { 0.1f, 0.2f, 0.22f, 0.26f, 0.6f, 0.9f });
            Add("inspect_to_fire", 1.6f, t =>
            {
                var m = LookedOver(Body(), t, (1f - 0.1f) / inspect);
                m.Shot = t >= 1f && t < 1f + 1f / 60f - 1e-3f;
                return m;
            }, new[] { 0.3f, 0.6f, 0.63f, 0.66f, 0.7f, 0.9f });
            Add("sprint_to_fire", 1.4f, t =>
            {
                var m = t < 0.5f ? Sprint(sprint) : Body(0f, run);
                m.Shot = t >= 0.5f && t < 0.5f + 1f / 60f;
                return m;
            }, new[] { 0.2f, 0.36f, 0.38f, 0.45f, 0.6f, 0.9f }, moves: true);
            if (weapon.PerShellReload)
            {
                var reload = (weapon.ReloadStartMs + 3 * weapon.ReloadPerRoundMs + weapon.ReloadEndMs) / 1000f;
                Add("reload_tactical", reload + 0.5f, t => Stage(Body(), WeaponPhase.Reloading, t, 0.1f,
                    (WeaponState.StageShellStart, weapon.ReloadStartMs), (WeaponState.StageShellRound, weapon.ReloadPerRoundMs),
                    (WeaponState.StageShellRound, weapon.ReloadPerRoundMs), (WeaponState.StageShellRound, weapon.ReloadPerRoundMs),
                    (WeaponState.StageShellEnd, weapon.ReloadEndMs)), Spread(6));
                Add("reload_interrupted", 2f, t =>
                {
                    // The trigger stops it half way through a shell.
                    var m = Stage(Body(), WeaponPhase.Reloading, t, 0.1f, (WeaponState.StageShellStart, weapon.ReloadStartMs),
                        (WeaponState.StageShellRound, weapon.ReloadPerRoundMs / 2), (WeaponState.StageShellEnd, weapon.ReloadEndMs));
                    if (m.Weapon.Phase == WeaponPhase.Reloading && m.Weapon.Stage == WeaponState.StageShellRound)
                    {
                        m.Weapon.StageSecondsLeft += weapon.ReloadPerRoundMs / 2000f;
                    }

                    return m;
                }, Spread(6));
                return list;
            }

            Add("reload_tactical", weapon.ReloadTacticalMs / 1000f + 0.5f, t => Stage(Body(), WeaponPhase.Reloading, t, 0.1f,
                (WeaponState.StageReloadWhole, weapon.ReloadTacticalMs)), Spread(6, 0.85f));
            Add("reload_empty", weapon.ReloadEmptyMs / 1000f + 0.5f, t =>
            {
                var m = Stage(Body(), WeaponPhase.Reloading, t, 0.1f, (WeaponState.StageReloadWhole, weapon.ReloadEmptyMs));
                m.Weapon.MagazineEmpty = t < 0.1f + weapon.ReloadEmptyMs / 1000f;
                return m;
            }, Spread(6, 0.88f));
            Add("reload_running", weapon.ReloadTacticalMs / 1000f + 0.5f, t => Stage(Body(0f, run), WeaponPhase.Reloading, t, 0.1f,
                (WeaponState.StageReloadWhole, weapon.ReloadTacticalMs)), Spread(6, 0.85f), moves: true);
            return list;
        }

        private static float[] Spread(int count, float end = 0.95f)
        {
            var keys = new float[count];
            for (var i = 0; i < count; i++)
            {
                keys[i] = end * (i + 0.5f) / count;
            }

            return keys;
        }

        /// <summary>0 up to +60, down to -60 and back.</summary>
        private static float Sweep(float t) => t < 0f ? 0f : 60f * Mathf.Sin(Mathf.Clamp01(t) * 2f * Mathf.PI);

        private static ReviewMoment Body(float x = 0f, float z = 0f, bool crouch = false) => new ReviewMoment
        {
            Body = new CharacterAnimInput
            {
                Grounded = true, Velocity = new Vector3(x, 0f, z), Posture = crouch ? Posture.Crouch : Posture.Stand,
            },
        };

        private static ReviewMoment Aim(ReviewMoment m)
        {
            m.Body.Aiming = true;
            m.Weapon.Aiming = true;
            return m;
        }

        private static ReviewMoment Sprint(float speed)
        {
            var m = Body(0f, speed);
            m.Weapon.Sprinting = true;
            return m;
        }

        private static ReviewMoment Pitched(ReviewMoment m, float pitch)
        {
            m.Body.AimPitch = pitch;
            return m;
        }

        private static ReviewMoment Stage(ReviewMoment m, WeaponPhase phase, float t, float start, params (byte Stage, int Ms)[] stages)
        {
            var at = start;
            foreach (var (stage, ms) in stages)
            {
                var seconds = Mathf.Round(ms / 1000f / Tick) * Tick;
                if (t >= at - 1e-4f && t < at + seconds - 1e-4f)
                {
                    var ticks = Mathf.Floor((t - at) / Tick + 1e-3f);
                    m.Weapon.Phase = phase;
                    m.Weapon.Stage = stage;
                    m.Weapon.StageSecondsLeft = seconds - ticks * Tick;
                    return m;
                }

                at += seconds;
            }

            return m;
        }
    }
}
