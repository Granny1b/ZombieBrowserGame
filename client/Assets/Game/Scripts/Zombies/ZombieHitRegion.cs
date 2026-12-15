using UnityEngine;

namespace Game.Zombies
{
    /// <summary>Optional local query proxy. Enabling one does not authorize any gameplay outcome.</summary>
    public sealed class ZombieHitRegion : MonoBehaviour
    {
        public ZombiePart part;
        public Collider volume;
        public ModularZombie Owner => GetComponentInParent<ModularZombie>();
        public bool Available => Owner && !ZombieAnatomy.Missing(Owner.Loss, part) && !Owner.IsDead;
    }
}
