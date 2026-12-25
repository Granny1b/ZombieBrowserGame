using Game.Net;
using UnityEngine;

namespace Game.Player
{
    /// <summary>
    /// A dead player's weapon (ADR 034): it leaves the hands and lies flat on the ground beside the body. What hangs on the body
    /// stays where it hangs. After the fall nothing is posed any more.
    /// </summary>
    public sealed partial class PlayerWeaponView
    {
        // Where it lies, in the space of the player that does not fall: beside the chest, its muzzle to the feet and a little out.
        private const float Beside = 0.62f, BesideBarehanded = 0.8f, AtTheChest = -0.95f, Outward = 24f;
        private const float HalfLength = 0.3f; // metres from its middle, where the ground is asked for
        private const float MostSlope = 35f; // degrees: on an edge it lies as if it were less steep
        private const float Sunk = 0.006f;

        private bool _fallen, _lies;
        private bool _weaponOnTheBack; // one is carried, so the harness is worn when there is no backpack
        private Transform _root;
        private Vector3 _laidAt; // the player when the ground was asked for
        private Vector3 _heldPosition, _restPosition;
        private Quaternion _heldRotation = Quaternion.identity, _restRotation = Quaternion.identity;
        private Vector3 _stanceAtDeath; // torso yaw, head tilt, torso pitch

        /// <summary>The player is dead and <see cref="Fall"/> has it.</summary>
        public bool Fallen => _fallen;

        /// <summary>A backpack or the harness for a weapon: something a fallen body lies on.</summary>
        public bool SomethingOnTheBack => _gear != null && (_weaponOnTheBack || !string.IsNullOrEmpty(_gear.Look.Pack));

        /// <summary>
        /// Each frame of a dead player instead of <see cref="Show"/>, which must have shown it at least once before.
        /// </summary>
        /// <param name="root">The player itself, which stays upright while this body tips over.</param>
        /// <param name="share">Of the fall, 0..1.</param>
        public void Fall(Transform root, float share, float dt)
        {
            if (_visuals == null)
            {
                return;
            }

            if (!_fallen)
            {
                StartFall(root);
            }

            Detail();
            FollowBody();
            Fold = Mathf.MoveTowards(Fold, 0f, dt / FoldTime); // not at once: the camera stands back by it
            if (_release > 0f)
            {
                LetGo(dt);
                var rest = Mathf.SmoothStep(0f, 1f, _release);
                _driver?.SetStance(_stanceAtDeath.x * rest, _stanceAtDeath.y * rest, _stanceAtDeath.z * rest, 0f);
            }

            if (_current == null || _lies && (_root.position - _laidAt).sqrMagnitude < 0.0004f)
            {
                return; // it moves on only when the server puts the body somewhere else
            }

            _lies = share >= 1f && (_root.position - _laidAt).sqrMagnitude < 0.0004f;
            LayDown();
            var smooth = Mathf.SmoothStep(0f, 1f, share);
            var place = Vector3.Lerp(_heldPosition, _restPosition, smooth);
            place.y = Mathf.Lerp(_heldPosition.y, _restPosition.y, share * share);
            _current.Transform.localPosition = place;
            _current.Transform.localRotation = Quaternion.Slerp(_heldRotation, _restRotation, smooth);
        }

        private void StartFall(Transform root)
        {
            _fallen = true;
            _lies = false;
            _root = root;
            _laidAt = root.position;
            _next = NoWeapon;
            _stanceAtDeath = _shownStance;
            _release = 0f;
            if (_driver != null)
            {
                _driver.LookShare = 1f;
                _driver.SetStance(0f, 0f, 0f, 0f);
                _driver.SetStep(Vector3.zero);
            }

            if (_right != null && _rightKnown && _current != null)
            {
                (_rightFrom, _leftReleaseFrom) = (_right.Read(), _left.Read());
                _releaseLeft = true;
                _release = 1f;
            }

            _model.Transfers = false;
            _moving = _handles = false;
            _weaponSeam = _rightSeam = _leftSeam = default;
            _foldSpeed = _inspecting = 0f;
            if (_current == null)
            {
                return;
            }

            Rest(_current);
            _current.Round?.Show(false);
            _current.Transform.SetParent(root, true);
            _heldPosition = _current.Transform.localPosition;
            _heldRotation = _current.Transform.localRotation;
        }

        /// <summary>A player lives in this view again: the weapon comes back with its body.</summary>
        private void StandUp()
        {
            _fallen = _lies = false;
            if (_current != null)
            {
                _current.Transform.SetParent(transform, true);
            }
        }

        /// <summary>Its place on the ground as the level is there: on the right, else on the left, else where a wall leaves room.</summary>
        private void LayDown()
        {
            _laidAt = _root.position;
            var turn = Quaternion.Euler(0f, _root.eulerAngles.y, 0f);
            var beside = _right != null ? Beside : BesideBarehanded;
            var level = PhysicsLevelRaycaster.Instance;
            var from = _laidAt + turn * new Vector3(0f, 0.35f, AtTheChest);
            var side = 1f;
            var room = beside + HalfLength;
            if (level.Raycast(from, turn * Vector3.right, room, out var right))
            {
                var left = room;
                side = level.Raycast(from, turn * Vector3.left, room, out left) && left <= right ? 1f : -1f;
                beside = Mathf.Clamp((side > 0f ? right : left) - HalfLength, 0.1f, beside);
            }

            var middle = _laidAt + turn * new Vector3(side * beside, 0f, AtTheChest);
            var along = turn * Quaternion.Euler(0f, side * Outward, 0f) * Vector3.forward;
            var front = Ground(middle + along * HalfLength);
            var back = Ground(middle - along * HalfLength);
            var steep = Mathf.Tan(MostSlope * Mathf.Deg2Rad) * 2f * HalfLength;
            var higher = Mathf.Max(front, back);
            front = Mathf.Max(front, higher - steep);
            back = Mathf.Max(back, higher - steep);
            middle.y = (front + back) * 0.5f;
            along = along * (2f * HalfLength) + Vector3.up * (front - back);

            // On its side: the barrel along the ground, what was up points away from the body.
            var outward = Vector3.Cross(Vector3.up, along) * side;
            var lying = Quaternion.LookRotation(along, outward);
            var extents = Extents(_current, lying, out var centre);
            var position = middle + Vector3.up * (extents - Sunk) - centre;
            _restPosition = _root.InverseTransformPoint(position);
            _restRotation = Quaternion.Inverse(_root.rotation) * lying;
        }

        /// <summary>The level under a place near the dead: from a step above to a storey below its feet, else as high as those.</summary>
        private float Ground(Vector3 at) =>
            PhysicsLevelRaycaster.Instance.Raycast(new Vector3(at.x, _laidAt.y + 0.6f, at.z), Vector3.down, 1.8f, out var down)
                ? _laidAt.y + 0.6f - down : _laidAt.y;

        /// <summary>Half the height of a model lying like this, and the way from its origin to its middle.</summary>
        private static float Extents(Model model, Quaternion lying, out Vector3 centre)
        {
            var box = model.Box;
            centre = lying * box.center;
            var (x, y, z) = (lying * Vector3.right, lying * Vector3.up, lying * Vector3.forward);
            return Mathf.Abs(x.y) * box.extents.x + Mathf.Abs(y.y) * box.extents.y + Mathf.Abs(z.y) * box.extents.z;
        }

        /// <summary>What the model fills, in its own space; measured once, when it is built.</summary>
        private static Bounds BoxOf(Transform model, Renderer[] parts)
        {
            var box = new Bounds();
            var first = true;
            var toModel = model.worldToLocalMatrix;
            foreach (var part in parts)
            {
                var mesh = part.TryGetComponent<MeshFilter>(out var filter) ? filter.sharedMesh : null;
                if (mesh == null)
                {
                    continue;
                }

                var matrix = toModel * part.transform.localToWorldMatrix;
                for (var corner = 0; corner < 8; corner++)
                {
                    var sign = new Vector3((corner & 1) * 2 - 1, (corner & 2) - 1, (corner >> 2) * 2 - 1);
                    var point = matrix.MultiplyPoint3x4(mesh.bounds.center + Vector3.Scale(mesh.bounds.extents, sign));
                    if (first)
                    {
                        box = new Bounds(point, Vector3.zero);
                        first = false;
                    }
                    else
                    {
                        box.Encapsulate(point);
                    }
                }
            }

            return box;
        }
    }

    /// <summary>How a dead body lies: on its back on the ground, and on its pack when it carries one.</summary>
    public static class DeathPose
    {
        private const float BackBehindTheFeet = 0.1f; // metres: the body tips about its feet, its back is this far behind them
        private const float OnThePack = 11f; // degrees

        /// <param name="body">The child of the player that falls, its origin at the feet.</param>
        /// <param name="onAPack"><see cref="PlayerWeaponView.SomethingOnTheBack"/>.</param>
        public static void Lie(Transform body, float share, bool onAPack)
        {
            var t = share * share;
            body.localPosition = new Vector3(0f, BackBehindTheFeet * t, 0f);
            body.localRotation = Quaternion.Euler(-(90f - (onAPack ? OnThePack : 0f)) * t, 0f, 0f);
        }
    }
}
