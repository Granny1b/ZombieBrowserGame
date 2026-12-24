using Game.Net;

namespace Game.Weapons
{
    /// <summary>Where a shot hits a player and what is worn there, for the numbers and the charts.</summary>
    public readonly struct HitTarget
    {
        public readonly HitboxRegion Region;
        public readonly int ArmorPermille;
        public readonly string Name;

        public HitTarget(HitboxRegion region, int armorPermille, string name) => (Region, ArmorPermille, Name) = (region, armorPermille, name);

        public static HitTarget Body => new HitTarget(HitboxRegion.Torso, 0, "Body, without a vest");
    }
}
