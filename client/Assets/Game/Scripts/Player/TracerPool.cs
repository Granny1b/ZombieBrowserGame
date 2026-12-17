using Game.Core;
using Game.Net;
using UnityEngine;

namespace Game.Player
{
    /// <summary>
    /// Client-only tracers of a player's shots (ADR 003, D5: "fire from muzzle" is visual only; ADR 005 round 1): a pool of
    /// short lines from a visual muzzle point to where each shot ends (the hit, the blocking wall or the range). Replaces
    /// the single-line ShotTracer, which an automatic weapon (up to one shot per tick) cut short. Never used for hits;
    /// the shot itself starts at the eye. Sits on the player's graphics child (the grey-box generator adds it with the
    /// committed tracer material); does nothing on the dedicated server.
    /// </summary>
    public sealed class TracerPool : MonoBehaviour
    {
        /// <summary>Lines kept at most: 0.5 s of shots at 1800 RPM. The oldest visible line is reused beyond that.</summary>
        public const int Capacity = 16;

        private const float StreakLength = 11f;

        [Tooltip("Material of the lines (a committed placeholder material). Without one no tracer is drawn.")]
        [SerializeField] private Material _material;

        private readonly LineRenderer[] _lines = new LineRenderer[Capacity];
        private readonly float[] _hideAt = new float[Capacity];
        private readonly Vector3[] _from = new Vector3[Capacity];
        private readonly Vector3[] _to = new Vector3[Capacity];
        private readonly float[] _shownAt = new float[Capacity];
        private int _created;
        private int _visible;

        /// <summary>Lines currently shown (tests and the debug overlay).</summary>
        public int Visible => _visible;

        /// <summary>The material of the lines (the generator sets it).</summary>
        public Material Material
        {
            get => _material;
            set => _material = value;
        }

        /// <summary>
        /// The visual muzzle: the right hand of a humanoid model when there is one, else <paramref name="eye"/> plus
        /// <paramref name="fallbackOffset"/> (x to the shoulder side, y up, z forward along <paramref name="yaw"/>).
        /// </summary>
        public static Vector3 MuzzlePoint(Animator animator, Vector3 eye, float yaw, bool shoulderLeft,
            Vector3 fallbackOffset)
        {
            if (animator != null && animator.isHuman)
            {
                var hand = animator.GetBoneTransform(HumanBodyBones.RightHand);
                if (hand != null)
                {
                    return hand.position;
                }
            }

            var offset = fallbackOffset;
            if (shoulderLeft)
            {
                offset.x = -offset.x;
            }

            return eye + Quaternion.Euler(0f, yaw, 0f) * offset;
        }

        /// <summary>
        /// Where a shot may be drawn from: <paramref name="muzzle"/>, but never behind a level surface (a long barrel reaches
        /// through a wall the player stands at) nor past the end of the shot <paramref name="distance"/> metres from the eye
        /// (a target closer than the barrel), so the flash, the tracer and the visual bullet always go forwards.
        /// </summary>
        public static Vector3 ClearMuzzle(ILevelRaycaster level, Vector3 muzzle, Vector3 eye, Vector3 direction, float distance)
        {
            var reach = muzzle - eye;
            var length = reach.magnitude;
            if (length > 1e-3f && level.Raycast(eye, reach / length, length, out var wall))
            {
                muzzle = eye + reach * (Mathf.Max(0f, wall - 0.05f) / length);
            }

            return Vector3.Dot(eye + direction * distance - muzzle, direction) > 0.05f ? muzzle : eye + direction * (distance * 0.5f);
        }

        /// <summary>
        /// A bright streak that flies from <paramref name="from"/> to <paramref name="to"/>; without the effect materials a
        /// line for <paramref name="seconds"/>.
        /// </summary>
        public void Show(Vector3 from, Vector3 to, float seconds, float width)
        {
            if (seconds <= 0f || _material == null || GameInfo.IsDedicatedServer)
            {
                return;
            }

            var line = Take(out var index);
            line.startWidth = width;
            line.endWidth = width * 0.5f;
            _from[index] = from;
            _to[index] = to;
            _shownAt[index] = Time.time;
            var fx = CombatFx.Instance;
            if (fx != null)
            {
                line.sharedMaterial = fx.TracerMaterial;
                line.startWidth = width * 0.6f;
                line.endWidth = width * 1.6f;
                line.startColor = line.endColor = GameFeel.Active.TracerColour;
                seconds = (Vector3.Distance(from, to) + StreakLength) / GameFeel.Active.TracerSpeed;
                Fly(index, 0f);
            }
            else
            {
                line.SetPosition(0, from);
                line.SetPosition(1, to);
            }

            if (!line.enabled)
            {
                line.enabled = true;
                _visible++;
            }

            _hideAt[index] = Time.time + seconds;
        }

        /// <summary>Where the streak is after <paramref name="age"/> seconds. The first picture already shows it in full.</summary>
        private void Fly(int index, float age)
        {
            var way = _to[index] - _from[index];
            var length = way.magnitude;
            if (length < 1e-3f)
            {
                return;
            }

            way /= length;
            var tail = age * GameFeel.Active.TracerSpeed;
            _lines[index].SetPosition(0, _from[index] + way * Mathf.Min(tail, length));
            _lines[index].SetPosition(1, _from[index] + way * Mathf.Min(tail + StreakLength, length));
        }

        /// <summary>A hidden line (created on demand up to <see cref="Capacity"/>), else the one that hides soonest.</summary>
        private LineRenderer Take(out int index)
        {
            for (var i = 0; i < _created; i++)
            {
                if (!_lines[i].enabled)
                {
                    index = i;
                    return _lines[i];
                }
            }

            if (_created < Capacity)
            {
                index = _created++;
                var go = new GameObject("Tracer" + index);
                go.transform.SetParent(transform, false);
                go.layer = gameObject.layer;
                var line = go.AddComponent<LineRenderer>();
                line.sharedMaterial = _material;
                line.useWorldSpace = true;
                line.positionCount = 2;
                line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                line.receiveShadows = false;
                line.enabled = false;
                _lines[index] = line;
                return line;
            }

            index = 0;
            for (var i = 1; i < Capacity; i++)
            {
                if (_hideAt[i] < _hideAt[index])
                {
                    index = i;
                }
            }

            return _lines[index];
        }

        private void Update()
        {
            if (_visible == 0)
            {
                return;
            }

            var now = Time.time;
            for (var i = 0; i < _created; i++)
            {
                if (!_lines[i].enabled)
                {
                    continue;
                }

                if (now >= _hideAt[i])
                {
                    _lines[i].enabled = false;
                    _visible--;
                }
                else if (CombatFx.Instance != null)
                {
                    Fly(i, now - _shownAt[i]);
                }
            }
        }
    }
}
