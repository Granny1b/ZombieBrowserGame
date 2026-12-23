using System;
using System.Collections.Generic;
using Game.Net.Combat;
using UnityEngine;

namespace Game.Net.FishNet
{
    /// <summary>
    /// <c>-bot -botSniper</c> (ADR 038, tests only): it stands still and aims, turns a step at a time until its scope shows a player
    /// it can see, and shoots at the farthest one. It leaves everybody alone whom it would also get without a scope. After each shot it
    /// looks away, in turn for less and for more than <see cref="ScopeSight.HoldTicks"/>, and logs whether that player was there all the time. Needs a weapon with a
    /// strong scope: <c>-botWeapon weapon.sniper_bolt</c>.
    /// </summary>
    internal sealed class BotSniper
    {
        // Long enough for the server to notice and for the first poses to come; the steps are narrower than the sight.
        private const uint LookTicks = 45;
        private const float StepDegrees = 20f;
        private const float FromMetres = NetInterest.PlayerViewDistance * (1f + NetInterest.PlayerHideMargin) + 2f;
        private const uint ShortAway = 60;
        private const uint LongAway = 150;

        private static bool _listens;
        private static string _lastShot = "none";
        private readonly FishNetPredictedMotor _motor;
        private readonly Dictionary<FishNetPredictedMotor, uint> _drawnSince = new Dictionary<FishNetPredictedMotor, uint>();
        private float _yaw;
        private uint _nextStep; // 0: just spawned, and still has who stood around the last life
        private FishNetPredictedMotor _target;
        private FishNetPredictedMotor _watched; // while it looks away
        private uint _awayFrom, _awayUntil, _goneAfter;
        private bool _longAway;
        private bool _spawning = true;

        /// <summary>It has nothing left for zombies now.</summary>
        public bool IsBusy => _target != null || _awayUntil != 0u;

        private BotSniper(FishNetPredictedMotor motor)
        {
            _motor = motor;
            if (!_listens)
            {
                _listens = true;
                ClientCombatEvents.HitConfirmed += info => Debug.Log($"[Bot] sniper: hit confirmed{(info.Killed ? ", killed" : string.Empty)}; last shot {_lastShot}");
            }
        }

        /// <summary>Null for every other bot.</summary>
        public static BotSniper ForThisBot(FishNetPredictedMotor motor) =>
            BotAim.IsBot && Array.IndexOf(Environment.GetCommandLineArgs(), "-botSniper") >= 0 ? new BotSniper(motor) : null;

        /// <summary>Where it stands and looks this tick, and at whom it may shoot.</summary>
        public FishNetPredictedMotor Look(ref PlayerInput input, Vector3 eye)
        {
            var tick = _motor.TimeManager.LocalTick;
            input.Move = Vector2.zero;
            input.Buttons = PlayerButtons.Aim;
            _target = null;
            if (_nextStep == 0u) _nextStep = tick + LookTicks;
            _spawning &= tick < _nextStep;
            var farthest = _spawning ? null : Farthest(eye, tick);
            if (_awayUntil != 0u)
            {
                Watch(tick);
            }
            else if (farthest != null)
            {
                _target = farthest;
                AimMath.YawPitch(HitboxLayout.TorsoCentre(farthest.VisualPose) - eye, out _yaw, out var pitch);
                _nextStep = tick + LookTicks;
                input.Yaw = _yaw;
                input.Pitch = pitch;
                return farthest;
            }
            else if (tick >= _nextStep)
            {
                _nextStep = tick + LookTicks;
                _yaw = Mathf.Repeat(_yaw + StepDegrees, 360f);
            }

            input.Yaw = _awayUntil != 0u ? Mathf.Repeat(_yaw + 90f, 360f) : _yaw;
            input.Pitch = 0f;
            return null;
        }

        public void OnShot(float metres)
        {
            if (_target == null)
            {
                return;
            }

            var tick = _motor.TimeManager.LocalTick;
            _lastShot = $"at player {_target.ObjectId}, {metres:0} m away, drawn for {tick - _drawnSince[_target]} ticks";
            Debug.Log($"[Bot] sniper: shot {_lastShot}");
            _watched = _target;
            _awayFrom = tick;
            _awayUntil = tick + (_longAway ? LongAway : ShortAway);
            _longAway = !_longAway;
            _goneAfter = 0u;
        }

        private void Watch(uint tick)
        {
            if (_goneAfter == 0u && (_watched == null || !_watched.IsSpawned || !_watched.IsDrawn))
            {
                _goneAfter = tick - _awayFrom;
            }

            if (tick >= _awayUntil)
            {
                Debug.Log($"[Bot] sniper: looked away for {_awayUntil - _awayFrom} ticks, the player was {(_goneAfter == 0u ? "there all the time" : $"gone after {_goneAfter}")}");
                _awayUntil = 0u;
                _watched = null;
                _nextStep = tick + LookTicks;
            }
        }

        private FishNetPredictedMotor Farthest(Vector3 eye, uint tick)
        {
            FishNetPredictedMotor farthest = null;
            var best = FromMetres;
            foreach (var other in FishNetPredictedMotor.Spawned)
            {
                if (other == _motor || !other.IsDrawn)
                {
                    _drawnSince.Remove(other);
                    continue;
                }

                if (!_drawnSince.ContainsKey(other))
                {
                    _drawnSince[other] = tick;
                }

                var way = HitboxLayout.TorsoCentre(other.VisualPose) - eye;
                var metres = way.magnitude;
                if (!other.IsDeadView && metres > best && metres <= ScopeSight.ReachMetres &&
                    !PhysicsLevelRaycaster.Instance.Raycast(eye, way / metres, metres, out _))
                {
                    best = metres;
                    farthest = other;
                }
            }

            return farthest;
        }
    }
}
