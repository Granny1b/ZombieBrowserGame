using System.Collections.Generic;
using Game.Net.Combat;
using Game.Weapons;
using UnityEngine;

namespace Game.Player
{
    /// <summary>The empty magazine that falls out of a reload (ADR 046, K7), and what the camera asks this view for.</summary>
    public sealed partial class PlayerWeaponView
    {
        /// <summary>How far the player is with looking the weapon over, 0..1; -1 = not (<see cref="WeaponInspect"/>).</summary>
        public float Inspect = -1f;

        /// <summary>How far the weapon is folded in front of a wall, 0..1.</summary>
        public float Fold;

        private static readonly List<MeshRenderer> MagazineParts = new List<MeshRenderer>();
        private bool _letGo; // this reload's magazine is on its way down

        /// <summary>How the weapon in the hands feels; false without one.</summary>
        public bool TryGetFeel(out WeaponFeel feel)
        {
            feel = default;
            return _current != null && _visuals != null && _visuals.TryFindFeel(_current.ModelId, _current.Entry.Hold, out feel);
        }

        /// <summary>
        /// The hand lets go of the old magazine in the moment it is hidden. Only where the magazine is known to have been empty:
        /// in one's own hands, and on a host in everybody's. Of other players the server says only that they reload.
        /// </summary>
        private void DropMagazine(in WeaponPose pose)
        {
            if (_model.ShownPhase != WeaponPhase.Reloading || !_model.ReloadsEmpty)
            {
                _letGo = false;
                return;
            }

            if (_letGo || !pose.MagazineHidden || _current.Magazine == null || _hidden || _camera == null)
            {
                return;
            }

            _letGo = true;
            if (!TryGetFeel(out var feel) || !feel.DropsMagazine)
            {
                return;
            }

            _current.Magazine.GetComponentsInChildren(true, MagazineParts);
            foreach (var part in MagazineParts)
            {
                if (part.enabled && FallingMagazines.Drop(part, transform.eulerAngles.y, _camera.transform.position))
                {
                    break;
                }
            }

            MagazineParts.Clear();
        }
    }
}
