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
    /// adds it to the graphics child at run time. Ids: <c>sfx.weapon.&lt;name&gt;.*</c> (<see cref="SoundId"/>: a weapon can use
    /// another one's) and <c>sfx.player.*</c>; a sound that is not there is simply not heard.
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
            public float RackDelay;

            /// <summary>How much slower an empty reload is, for the bolt action whose empty reload is the same one drawn out.</summary>
            public float EmptyPitch = 1f;
        }

        private static WeaponSounds[] _weapons;
        private static WeaponCatalog _weaponsOf;

        private PlayerAudioInput _last;
        private bool _known;
        private GameAudio.Voice _reload, _rack;
        private float _cycleAt = float.PositiveInfinity;
        private float _rackAt = float.PositiveInfinity;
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

        /// <summary>The id of the weapon's own sound: "fire" of weapon.ar_carbine is sfx.weapon.ar_carbine.fire.</summary>
        public static string OwnSoundId(WeaponDefinition weapon, string suffix) => "sfx." + weapon.Id + "." + suffix;

        /// <summary>
        /// Which sound a weapon makes for an event (ADR 012 E7; the game, the Weapon Creator and the tests all ask here). Its own
        /// id when there is such a sound, else the one its field names (fire, dryfire, reload), else the same event of the weapon
        /// it borrows from (the one <see cref="WeaponDefinition.FireSoundId"/> names), else what that weapon makes, which may borrow
        /// too, else its own id, which is silent. Null when it never makes that sound: "shell" is only for a weapon that is loaded
        /// round by round.
        /// </summary>
        /// <param name="suffix">fire, far, dryfire, reload, rack, shell, cycle, equip, contact or wall.</param>
        /// <param name="has">Whether a sound with that id exists.</param>
        /// <param name="find">The weapon with that id, or null.</param>
        /// <param name="steps">How many weapons may borrow from each other: ends a circle.</param>
        public static string SoundId(WeaponDefinition weapon, string suffix, System.Func<string, bool> has,
            System.Func<string, WeaponDefinition> find = null, int steps = 8)
        {
            if (suffix == "shell" && !weapon.PerShellReload)
            {
                return null;
            }

            var own = OwnSoundId(weapon, suffix);
            if (has(own))
            {
                return own;
            }

            var named = suffix switch
            {
                "fire" => weapon.FireSoundId,
                "dryfire" => weapon.DryFireSoundId,
                "reload" => weapon.ReloadSoundId,
                _ => null,
            };
            if (!string.IsNullOrEmpty(named) && has(named))
            {
                return named;
            }

            // A pump or bolt after every shot would be wrong for automatic fire.
            const string sfx = "sfx.", fire = ".fire";
            var source = weapon.FireSoundId;
            if (source != null && source.EndsWith(fire, System.StringComparison.Ordinal) && !(suffix == "cycle" && weapon.FireModes.Has(FireMode.Auto)))
            {
                var borrowed = source.Substring(0, source.Length - fire.Length) + "." + suffix;
                if (has(borrowed))
                {
                    return borrowed;
                }

                var donor = steps > 0 && source.StartsWith(sfx, System.StringComparison.Ordinal) && source.Length > sfx.Length + fire.Length
                    ? find?.Invoke(source.Substring(sfx.Length, source.Length - sfx.Length - fire.Length))
                    : null;
                if (donor != null && donor != weapon)
                {
                    var theirs = SoundId(donor, suffix, has, find, steps - 1);
                    if (theirs != null && has(theirs))
                    {
                        return theirs;
                    }
                }
            }

            return own;
        }

        /// <summary>When the slide or charging handle is heard in an empty reload, seconds after its start: where the hands work it.</summary>
        public static float RackAt(int reloadEmptyMs) => Mathf.Round(reloadEmptyMs * 0.069f) / 100f;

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
                string Id(string suffix) => SoundId(weapon, suffix, GameAudio.Has, catalog.FindWeapon);
                var sounds = new WeaponSounds
                {
                    Fire = Id("fire"), Far = Id("far"), Dry = Id("dryfire"), Reload = Id("reload"), Equip = Id("equip"), Shell = Id("shell"),
                    Cycle = Id("cycle"), Wall = Id("wall"), Contact = Id("contact"), Rack = Id("rack"),
                };
                var hasCycle = GameAudio.Has(sounds.Cycle);
                sounds.HasShell = GameAudio.Has(sounds.Shell);
                sounds.HasRack = !weapon.PerShellReload && GameAudio.Has(sounds.Rack);
                sounds.CycleDelay = hasCycle ? 0.28f : float.PositiveInfinity;
                if (sounds.HasRack)
                {
                    sounds.RackDelay = Mathf.Max(0f, RackAt(weapon.ReloadEmptyMs) - GameAudio.Set.Find(sounds.Rack).Delay); // the set adds its own
                }
                else if (hasCycle && weapon.ReloadEmptyMs > weapon.ReloadTacticalMs)
                {
                    sounds.EmptyPitch = Mathf.Max(0.7f, weapon.ReloadTacticalMs / (float)weapon.ReloadEmptyMs);
                }

                _weapons[index] = sounds;
            }

            return _weapons[index];
        }

        private GameAudio.Voice Say(string id, bool local, float gain = 1f, float pitch = 1f) =>
            local ? GameAudio.PlayOwn(id, gain, pitch) : GameAudio.Play(id, transform, Hands, gain, pitch);

        /// <summary>The weapon in the hands has a silencer (ADR 034).</summary>
        public bool Silenced { get; set; }

        // The packs have no silenced shot: until the owner picks one it is the weapon's own, quieter and lower, and not heard far off.
        private const float SilencedGain = 0.35f, SilencedPitch = 0.8f;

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
                GameAudio.PlayOwn(sounds.Fire, Silenced ? SilencedGain : 1f, Silenced ? SilencedPitch : 1f);
                return;
            }

            var ears = Camera.main;
            var distance = ears != null ? Vector3.Distance(ears.transform.position, muzzle) : 0f;
            var far = FarShare(distance);
            if (Silenced)
            {
                GameAudio.Play(sounds.Fire, muzzle, SilencedGain * Mathf.Sqrt(1f - far), SilencedPitch);
                return;
            }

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
            _rackAt = float.PositiveInfinity;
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
                    if (empty && sounds.HasRack) _rackAt = Time.time + sounds.RackDelay;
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

            if (Time.time >= _rackAt)
            {
                _rackAt = float.PositiveInfinity;
                _rack = Say(sounds.Rack, now.Local);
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
