using Game.Net;

namespace Game.Player
{
    /// <summary>
    /// One hash over the character values server and clients must agree on: the movement definition (the owner
    /// predicts with it, the server simulates with it) and the hitbox layout (the client claims hits against it, the
    /// server rewinds it). Logged by the server at start and by every client when it connects (<c>[Defs]</c> lines), so
    /// a browser-cached WebGL build with other values than the server shows up in the logs. Client-only values (the
    /// camera) are not part of it. Content versions from the API replace this in Phase 5.
    /// </summary>
    public static class CharacterSettingsHash
    {
        /// <summary>Hash of the movement values (code defaults when <paramref name="movement"/> is null).</summary>
        public static uint Movement(CharacterMovementDefinition movement) => movement != null
            ? movement.ComputeHash()
            : CharacterMovementDefinition.ComputeHash(PlayerMotorSettings.Default,
                CharacterMovementDefinition.DefaultStandCapsule, CharacterMovementDefinition.DefaultCrouchCapsule,
                CharacterMovementDefinition.DefaultController);

        /// <summary>Hash of the hitbox values (the defaults when <paramref name="hitboxes"/> is null).</summary>
        public static uint Hitboxes(HitboxLayoutDefinition hitboxes) =>
            (hitboxes != null ? hitboxes.Bake() : HitboxLayoutSettings.Default).ComputeHash();

        public static uint Compute(CharacterMovementDefinition movement, HitboxLayoutDefinition hitboxes) =>
            StableHash.Add(StableHash.Add(StableHash.Begin(), Movement(movement)), Hitboxes(hitboxes));

        /// <summary>"character settings xxxxxxxx (movement 'name' xxxxxxxx, hitboxes 'name' xxxxxxxx)".</summary>
        public static string Describe(CharacterMovementDefinition movement, HitboxLayoutDefinition hitboxes) =>
            $"character settings {StableHash.Format(Compute(movement, hitboxes))} " +
            $"(movement '{(movement != null ? movement.name : "code defaults")}' {StableHash.Format(Movement(movement))}, " +
            $"hitboxes '{(hitboxes != null ? hitboxes.name : "code defaults")}' {StableHash.Format(Hitboxes(hitboxes))})";
    }
}
