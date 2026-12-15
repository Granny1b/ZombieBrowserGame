using UnityEngine;

namespace Game.Weapons
{
    /// <summary>
    /// Which published content version the committed weapon catalog is (ADR 005 W14, W15). Written by the Weapon
    /// Creator's publish (round 3) and committed with the assets. <see cref="VersionId"/> 0 means "dirty": never
    /// published, or the catalog changed since (its hash differs from <see cref="ContentHash"/>); the server then
    /// announces version 0 and the build script warns.
    /// </summary>
    [CreateAssetMenu(menuName = "Game/Weapons/Content Manifest", fileName = "ContentManifest")]
    public sealed class ContentManifest : ScriptableObject
    {
        [Tooltip("The API's content version id of the last publish (0 = never published).")]
        public long VersionId;

        [Tooltip("The catalog hash that was published (8 hex digits, StableHash.Format).")]
        public string ContentHash = string.Empty;

        [Tooltip("When it was published, ISO 8601 UTC.")]
        public string PublishedAt = string.Empty;

        [Tooltip("Who published it (the name the Creator sent; not authenticated).")]
        public string PublishedBy = string.Empty;

        [TextArea]
        public string Notes = string.Empty;
    }
}
