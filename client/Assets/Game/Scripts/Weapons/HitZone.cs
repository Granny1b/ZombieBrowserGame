namespace Game.Weapons
{
    /// <summary>
    /// Body region a server-side hit landed on (roadmap Phase 3 damage model: head / torso / limbs).
    /// Hitbox colliders are tagged with a zone; the weapon definition supplies the multiplier per zone.
    /// </summary>
    public enum HitZone : byte
    {
        Torso = 0,
        Head = 1,
        Limb = 2,
    }
}
