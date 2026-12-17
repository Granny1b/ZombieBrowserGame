using Game.Core;
using Game.Net;
using Game.Net.Combat;
using Game.Weapons;
using UnityEngine;

namespace Game.Player
{
    /// <summary>What a player does in this frame, as far as one can hear it.</summary>
    public struct PlayerAudioInput
    {
        /// <summary>The player at this screen: in the middle of the ears, and never behind a wall.</summary>
        public bool Local;
        public int WeaponIndex;
        public WeaponPhase Phase;
        public byte Stage;

        /// <summary>Rounds in the magazine, -1 when not known (other players).</summary>
        public int Magazine;
        public Vector3 Feet;
        public float Speed;
        public float VerticalSpeed;
        public bool Grounded, Crouched, Vaulting, Dead;
    }

    /// <summary>
    /// Client only: the sounds a player makes (shots near and far, reload, bolt, draw, swing, steps, jump, land). It follows
    /// the same state as the body and the weapon in the hands, so the sound never runs apart from the picture. The motor
    /// adds it to the graphics child at run time. Ids: <c>sfx.weapon.&lt;name&gt;.*</c> and <c>sfx.player.*</c>; a sound that is not
    /// there is simply not heard.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class PlayerAudio : MonoBehaviour
    {
        /// <summary>Between these distances a shot goes over from its near sound to its far one, metres.</summary>
        public const float NearUntil = 35f, FarFrom = 80f;

        private const float ShellEvery = 0.55f;

        // Others' reloads come without stages, only as long as they last: 0.4 s, 0.55 s per round and 0.5 s for the pump.
        private const float FirstShell = 0.97f; // a round later than it is, so that none is heard after the last
        private const float ShellFrame = 0.9f;
        private const float MinLandSpeed = 2.2f;
        private static readonly Vector3 Hands = new Vector3(0.15f, 1.25f, 0.35f);

        private sealed class WeaponSounds
        {
            public string Fire, Far, Dry, Reload, Equip, Shell, Cycle, Wall, Contact;
            public string Rack;
            public bool HasShell, HasRack;
            public float CycleDelay;

            /// <summary>How much slower an empty reload is, for the bolt action whose empty reload is the same one drawn out.</summary>
            public float EmptyPitch = 1f;
        }

        private static WeaponSounds[] _weapons;
        private static WeaponCatalog _weaponsOf;

        private PlayerAudioInput _last;
        private bool _known;
        private GameAudio.Voice _reload, _rack;
        private float _cycleAt = float.PositiveInfinity;
        private float _nextShell;
        private float _reloadSince;
        private float _walked;
        private float _fallSpeed;
        private float _airTime;
        private int _steps;
        private ThirdPersonCameraRig _rig;

        public static bool Wanted => !GameInfo.IsDedicatedServer && !Application.isBatchMode;

        /// <summary>The camera that feels this player's steps and landings (the local player's), or null.</summary>
        public ThirdPersonCameraRig Rig { set => _rig = value; }

        private static WeaponSounds Of(int index)
        {
            var catalog = WeaponCatalog.Active;
            if (catalog == null || index < 0 || index >= catalog.Weapons.Length || catalog.Weapons[index] == null)
            {
                return null;
            }

            if (_weapons == null || _weaponsOf != catalog)
            {
                _weaponsOf = catalog;
                _weapons = new WeaponSounds[catalog.Weapons.Length];
            }

            if (_weapons[index] == null)
            {
                var weapon = catalog.Weapons[index];
                var root = "sfx." + weapon.Id;
                _weapons[index] = new WeaponSounds
                {
                    Fire = Or(weapon.FireSoundId, root + ".fire"), Far = root + ".far", Dry = Or(weapon.DryFireSoundId, root + ".dryfire"),
                    Reload = Or(weapon.ReloadSoundId, root + ".reload"), Equip = root + ".equip", Shell = root + ".shell",
                    Cycle = root + ".cycle", Wall = root + ".wall", Contact = root + ".contact",
                    Rack = root + ".rack",
                    HasShell = GameAudio.Has(root + ".shell"),
                    HasRack = GameAudio.Has(root + ".rack"),
                    CycleDelay = GameAudio.Has(root + ".cycle") ? 0.28f : float.PositiveInfinity,
                };
                if (!_weapons[index].HasRack && GameAudio.Has(root + ".cycle") && weapon.ReloadEmptyMs > weapon.ReloadTacticalMs)
                {
                    _weapons[index].EmptyPitch = Mathf.Max(0.7f, weapon.ReloadTacticalMs / (float)weapon.ReloadEmptyMs);
                }
            }

            return _weapons[index];
        }

        private static string Or(string id, string fallback) => string.IsNullOrEmpty(id) ? fallback : id;

        private GameAudio.Voice Say(string id, bool local, float gain = 1f, float pitch = 1f) =>
            local ? GameAudio.PlayOwn(id, gain, pitch) : GameAudio.Play(id, transform, Hands, gain, pitch);

        /// <summary>A shot was drawn. <paramref name="listenerDistance"/> decides between the crack and the far rumble.</summary>
        public void Shot(int weaponIndex, Vector3 muzzle, bool local)
        {
            var sounds = Of(weaponIndex);
            if (sounds == null)
            {
                return;
            }

            _cycleAt = Time.time + sounds.CycleDelay;
            if (local)
            {
                GameAudio.PlayOwn(sounds.Fire);
                return;
            }

            var ears = Camera.main;
            var distance = ears != null ? Vector3.Distance(ears.transform.position, muzzle) : 0f;
            var far = FarShare(distance);
            GameAudio.Play(sounds.Fire, muzzle, Mathf.Sqrt(1f - far));
            GameAudio.Play(sounds.Far, muzzle, Mathf.Sqrt(far));
        }

        /// <summary>0 = only the near sound, 1 = only the far one.</summary>
        public static float FarShare(float distance) => Mathf.Clamp01((distance - NearUntil) / (FarFrom - NearUntil));

        public void DryFire()
        {
            var sounds = Of(_last.WeaponIndex);
            if (sounds != null) Say(sounds.Dry, _last.Local);
        }

        /// <summary>A swing of another player (its phase is not sent).</summary>
        public void Swing(int weaponIndex)
        {
            var sounds = Of(weaponIndex);
            if (sounds != null) Say(sounds.Fire, _last.Local);
        }

        /// <summary>The weapon in the hands met a wall or a body.</summary>
        public void MeleeContact(bool body)
        {
            var sounds = Of(_last.WeaponIndex);
            if (sounds != null) Say(body ? sounds.Contact : sounds.Wall, _last.Local);
        }

        /// <summary>One frame.</summary>
        public void Follow(in PlayerAudioInput now, float dt)
        {
            if (!_known)
            {
                _known = true;
                _last = now;
                return;
            }

            if (now.Dead)
            {
                StopReload();
                _last = now;
                return;
            }

            Weapon(now);
            Feet(now, dt);
            _last = now;
        }

        private void StopReload()
        {
            _reload.Stop();
            _rack.Stop();
        }

        private void Weapon(in PlayerAudioInput now)
        {
            var sounds = Of(now.WeaponIndex);
            if (now.WeaponIndex != _last.WeaponIndex)
            {
                _cycleAt = float.PositiveInfinity;
                StopReload();
                if (sounds != null) Say(sounds.Equip, now.Local);
            }

            if (sounds == null)
            {
                return;
            }

            if (Time.time >= _cycleAt)
            {
                _cycleAt = float.PositiveInfinity;
                if (now.Phase == WeaponPhase.Ready && now.Magazine != 0) Say(sounds.Cycle, now.Local);
            }

            var reloading = now.Phase == WeaponPhase.Reloading;
            if (reloading && _last.Phase != WeaponPhase.Reloading)
            {
                _cycleAt = float.PositiveInfinity;
                _reloadSince = Time.time;
                _nextShell = Time.time + FirstShell;
                if (!sounds.HasShell)
                {
                    var empty = now.Magazine == 0;
                    _reload = Say(sounds.Reload, now.Local, 1f, empty ? sounds.EmptyPitch : 1f);
                    if (empty && sounds.HasRack) _rack = Say(sounds.Rack, now.Local);
                }
            }
            else if (!reloading && _last.Phase == WeaponPhase.Reloading)
            {
                if (sounds.HasShell)
                {
                    if (now.Magazine < 0 && Finished(Time.time - _reloadSince)) Say(sounds.Cycle, now.Local);
                }
                else if (now.Phase != WeaponPhase.Ready || now.Magazine >= 0 && now.Magazine <= _last.Magazine)
                {
                    StopReload(); // broken off
                }
            }
            else if (reloading && sounds.HasShell && now.Magazine >= 0 && now.Stage == WeaponState.StageShellEnd)
            {
                if (_last.Stage != WeaponState.StageShellEnd) Say(sounds.Cycle, now.Local); // the pump closes the reload
            }
            else if (reloading && sounds.HasShell)
            {
                // The sound of a round starts with its stage (the set delays it until the hand is at the gate).
                var next = now.Magazine >= 0
                    ? now.Stage == WeaponState.StageShellRound && (_last.Stage != WeaponState.StageShellRound || now.Magazine > _last.Magazine)
                    : Time.time >= _nextShell;
                if (next)
                {
                    _nextShell = Time.time + ShellEvery;
                    Say(sounds.Shell, now.Local);
                }
            }

            if (now.Phase == WeaponPhase.Swing && _last.Phase != WeaponPhase.Swing)
            {
                Say(sounds.Fire, now.Local);
            }
        }

        /// <summary>Whether a per-round reload of somebody else that took so long was finished, and not broken off.</summary>
        private static bool Finished(float seconds)
        {
            var rounds = (seconds - ShellFrame) / ShellEvery;
            return rounds > 0.8f && Mathf.Abs(rounds - Mathf.Round(rounds)) < 0.2f;
        }

        private void Feet(in PlayerAudioInput now, float dt)
        {
            if (!now.Grounded)
            {
                if (_last.Grounded && now.VerticalSpeed > 1.5f && !now.Vaulting)
                {
                    GameAudio.Play("sfx.player.jump", now.Feet, now.Local ? 0.8f : 1f);
                }

                _airTime += dt;
                _fallSpeed = Mathf.Max(_fallSpeed, -now.VerticalSpeed);
                return;
            }

            if (!_last.Grounded && _airTime > 0.12f)
            {
                if (_fallSpeed > MinLandSpeed)
                {
                    GameAudio.Play("sfx.player.land", now.Feet, Mathf.Clamp(_fallSpeed / 7f, 0.35f, 1f));
                    if (_rig != null) _rig.Land(_fallSpeed);
                }

                _walked = 0f;
            }

            _airTime = 0f;
            _fallSpeed = 0f;
            if (now.Speed < 0.6f || now.Vaulting)
            {
                _walked = 0f;
                return;
            }

            _walked += now.Speed * dt;
            if (_walked < Stride(now.Speed))
            {
                return;
            }

            _walked = 0f;
            _steps++;
            var strength = Mathf.InverseLerp(0f, 7f, now.Speed);
            var gain = (now.Crouched ? 0.25f : Mathf.Lerp(0.35f, 1f, strength)) * (now.Local ? 0.7f : 1f);
            GameAudio.Play(Hard(now.Feet) ? "sfx.player.step_hard" : "sfx.player.step", now.Feet, gain, (_steps & 1) == 0 ? 0.97f : 1.03f);
            if (_rig != null && !now.Crouched)
            {
                _rig.Footfall(strength * strength);
            }
        }

        /// <summary>Metres from one footfall to the next: longer steps when faster.</summary>
        public static float Stride(float speed) => 0.55f + 0.22f * speed;

        /// <summary>Roads, floors and roofs; the open ground is a terrain.</summary>
        private static bool Hard(Vector3 feet) =>
            Physics.Raycast(feet + Vector3.up * 0.3f, Vector3.down, out var hit, 0.8f, GameLayers.LevelMask, QueryTriggerInteraction.Ignore) &&
            !(hit.collider is TerrainCollider);

        private void OnDisable()
        {
            StopReload();
            _known = false;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            _weapons = null;
            _weaponsOf = null;
        }
    }
}
