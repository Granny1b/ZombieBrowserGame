using Game.Core;
using Game.Net;
using Game.Net.Combat;
using UnityEngine;

namespace Game.Player
{
    /// <summary>
    /// Client only: what the local player hears and feels when the server confirms a hit, when it is hurt and when it dies.
    /// Installs itself like the HUD.
    /// </summary>
    public sealed class CombatFeedback : MonoBehaviour
    {
        /// <summary>Pellets and fast fire: hit sounds do not pile up.</summary>
        private const float HitGap = 0.045f;

        private ThirdPersonCameraRig _rig;
        private float _nextHit;
        private float _nextHurt;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            if (!PlayerAudio.Wanted)
            {
                return;
            }

            var go = new GameObject(nameof(CombatFeedback));
            DontDestroyOnLoad(go);
            go.AddComponent<CombatFeedback>();
            GameAudio.Occluder = (from, to) =>
            {
                var way = to - from;
                var distance = way.magnitude;
                return distance > 1f && PhysicsLevelRaycaster.Instance.Raycast(from, way / distance, distance - 0.5f, out _);
            };
        }

        private void OnEnable()
        {
            ClientCombatEvents.HitConfirmed += OnHit;
            ClientCombatEvents.Damaged += OnDamaged;
            ClientCombatEvents.LocalDied += OnDied;
        }

        private void OnDisable()
        {
            ClientCombatEvents.HitConfirmed -= OnHit;
            ClientCombatEvents.Damaged -= OnDamaged;
            ClientCombatEvents.LocalDied -= OnDied;
        }

        private ThirdPersonCameraRig Rig
        {
            get
            {
                if (_rig == null || !_rig.isActiveAndEnabled)
                {
                    var camera = Camera.main;
                    _rig = camera != null ? camera.GetComponent<ThirdPersonCameraRig>() : null;
                }

                return _rig;
            }
        }

        private void OnHit(HitConfirmInfo info)
        {
            var now = Time.unscaledTime;
            if (info.Killed)
            {
                GameAudio.PlayOwn("sfx.hit.kill");
                if (Rig != null) Rig.Shot(GameFeel.Active.KillKick);
            }

            if (now < _nextHit)
            {
                return;
            }

            _nextHit = now + HitGap;
            if (info.Blocked && !info.Killed) Blocked();
            else if (info.Region == HitboxRegion.Head) GameAudio.PlayOwn("sfx.hit.head");
            else if (!info.Killed) GameAudio.PlayOwn("sfx.hit.body");
            var local = NetServices.LocalPlayer;
            var motor = local != null ? local.GetComponent<IPlayerMotorView>() : null;
            if (motor != null && motor.State.Armed && motor.Loadout.Get(motor.State.Weapon.Slot).Settings.IsMelee)
            {
                var audio = local.GetComponentInChildren<PlayerAudio>();
                if (audio != null) audio.MeleeContact(true);
                if (Rig != null) Rig.Shot(GameFeel.Active.MeleeKick);
            }
        }

        /// <summary>A helmet stopped it: it must not sound like a hit on the head. Without a sound of its own, a dull body hit.</summary>
        private static void Blocked()
        {
            if (GameAudio.Has("sfx.hit.blocked")) GameAudio.PlayOwn("sfx.hit.blocked");
            else GameAudio.PlayOwn("sfx.hit.body", 0.9f, 1.6f);
        }

        private void OnDamaged(DamagedInfo info)
        {
            var strength = Mathf.Clamp01(info.AmountCentiHp * 0.01f / GameFeel.Active.HurtFullHp);
            if (Rig != null) Rig.Hurt(info.FromYaw, strength);
            if (Time.unscaledTime >= _nextHurt)
            {
                _nextHurt = Time.unscaledTime + 0.25f;
                GameAudio.PlayOwn("sfx.player.hurt", Mathf.Lerp(0.6f, 1f, strength));
            }
        }

        private void OnDied(LocalDeathInfo info) => GameAudio.PlayOwn("sfx.player.death");
    }
}
