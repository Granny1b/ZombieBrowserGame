using FishNet.Component.Transforming.Beta;
using UnityEngine;

namespace Game.Net.FishNet
{
    /// <summary>
    /// Moving a player by hand (ADR 017 A5). The server changes the state once, between two simulation steps; the owner learns it
    /// from the next reconcile like any correction, and the others from the player states of the same tick.
    /// </summary>
    public sealed partial class FishNetPredictedMotor
    {
        /// <summary>
        /// Server, only inside <see cref="FishNetSession.ServerBeforeStates"/>: elsewhere the state sent and the one shots rewind
        /// to would differ. The caller has checked that a standing player fits there. What it carries, its stamina and where it
        /// looks stay. False for a dead player.
        /// </summary>
        public bool ServerTeleport(Vector3 feet)
        {
            if (!IsServerStarted || !IsSpawned || IsDeadView)
            {
                return false;
            }

            _state.Position = feet;
            _state.HorizontalVelocity = Vector2.zero;
            _state.VerticalVelocity = 0f;
            _state.Grounded = true;
            _state.Sprinting = false;
            _state.VaultTicksLeft = 0;
            _state.VaultStart = _state.VaultEnd = Vector3.zero;
            _state.VaultArcHeight = _state.VaultRise = 0f;
            _body.Teleport(feet);
            return true;
        }

        /// <summary>
        /// The owner's picture is smoothed over a tick, and with it the camera would fly across the map. It cannot be moved during
        /// the reconcile (the smoother puts it back after the tick), and in LateUpdate the camera may have been there first. Here
        /// FishNet's ticks of this frame are over: its NetworkManager runs before everything else.
        /// </summary>
        private void Update()
        {
            if (!IsOwner || _isHostView || _isRemoteView || _graphics == null ||
                !PoseInterpolation.IsJump(_graphics.position, transform.position) ||
                !_graphics.TryGetComponent<NetworkTickSmoother>(out var smoother))
            {
                return;
            }

            smoother.SmootherController?.UniversalSmoother?.Teleport();
        }
    }
}
