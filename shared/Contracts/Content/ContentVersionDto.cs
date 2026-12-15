using System;

namespace Game.Contracts.Content
{
    /// <summary>One published content version (a row of <c>content_versions</c>).</summary>
    [Serializable]
    public class ContentVersionDto
    {
        /// <summary>Version id, increasing; 0 is never used (the client's "dirty").</summary>
        public long id;

        /// <summary>Publish time, ISO-8601 UTC (<see cref="Common.ContractFormats.DateTimeUtc"/>).</summary>
        public string publishedAt;

        /// <summary>Who published it.</summary>
        public string publishedBy;

        /// <summary>Free-text notes of the publish.</summary>
        public string notes;

        /// <summary>The client's weapon content hash of the published catalog (8 hex digits).</summary>
        public string contentHash;
    }

    /// <summary>
    /// Body of <c>POST</c> <see cref="Api.ApiRoutes.AdminContentWeapons"/>: the whole weapon catalog (a publish replaces
    /// the catalog, it is not a patch). Admin only.
    /// </summary>
    [Serializable]
    public class PublishContentRequest
    {
        /// <summary>Must equal <see cref="ContentSchema.Version"/>.</summary>
        public int schemaVersion;

        /// <summary>The client's weapon content hash of what it sends (8 hex digits), stored with the version.</summary>
        public string contentHash;

        /// <summary>Free-text notes.</summary>
        public string notes;

        /// <summary>Every weapon of the catalog, in catalog order.</summary>
        public WeaponDefinitionDto[] weapons;

        /// <summary>Every ammo type of the catalog.</summary>
        public AmmoDefinitionDto[] ammo;

        /// <summary>The combat rules (part of <see cref="contentHash"/>: they change baked weapon values).</summary>
        public CombatRulesDto rules;

        /// <summary>
        /// The version this publish was made from (the committed <c>ContentManifest</c>'s version id; 0 = the first
        /// publish). Optimistic concurrency: the API answers 409 when it is not the latest version, so two Creators
        /// publishing from different bases never overwrite each other silently.
        /// </summary>
        public long baseVersionId;

        /// <summary>Who publishes (a name the Creator sends from its settings; not authenticated), stored as <see cref="ContentVersionDto.publishedBy"/>.</summary>
        public string publishedBy;
    }

    /// <summary>Response of a publish: the new version.</summary>
    [Serializable]
    public class PublishContentResponse
    {
        /// <summary>The version that was created.</summary>
        public ContentVersionDto version;
    }

    /// <summary>Response of <c>GET</c> <see cref="Api.ApiRoutes.ContentVersions"/>, newest first.</summary>
    [Serializable]
    public class ContentVersionListResponse
    {
        /// <summary>The published versions.</summary>
        public ContentVersionDto[] versions;
    }

    /// <summary>
    /// Response of <c>GET</c> <see cref="Api.ApiRoutes.ContentVersionWeapons"/> (and of the latest version): the full
    /// catalog of one version, what the Weapon Creator's Pull writes back into the assets.
    /// </summary>
    [Serializable]
    public class ContentSnapshotResponse
    {
        /// <summary>The version.</summary>
        public ContentVersionDto version;

        /// <summary>The layout version the snapshot was stored with.</summary>
        public int schemaVersion;

        /// <summary>Its weapons, in catalog order.</summary>
        public WeaponDefinitionDto[] weapons;

        /// <summary>Its ammo types.</summary>
        public AmmoDefinitionDto[] ammo;

        /// <summary>Its combat rules (with weapons and ammo they rebuild the version's <see cref="ContentVersionDto.contentHash"/>).</summary>
        public CombatRulesDto rules;
    }
}
