using UnityEngine;

namespace Game.Player
{
    /// <summary>
    /// Unity sends OnAnimatorIK only to components on the Animator's own object (the instantiated character model), but
    /// the <see cref="PlayerAnimationDriver"/> sits on the player's graphics object. This forwards the callback; the driver
    /// adds it when it is given a humanoid Animator. Client only, purely visual.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class AnimatorIKRelay : MonoBehaviour
    {
        public PlayerAnimationDriver Driver { get; set; }

        private void OnAnimatorIK(int layerIndex)
        {
            if (Driver != null)
            {
                Driver.ApplyAimPitch(layerIndex);
            }
        }
    }
}
