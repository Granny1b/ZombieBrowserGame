using System;
using UnityEngine;

namespace Game.Player
{
    /// <summary>
    /// What one character model looks like in what it wears (ADR 028): which prefab or body mesh belongs to which item. It
    /// refers to bought art, so it only lives in the git-ignored local registry override, under <see cref="IdOf"/>
    /// (<c>LocalWearSetup</c>, editor). Without one a character keeps the look it is built with.
    /// </summary>
    public sealed class WearSet : ScriptableObject
    {
        [Serializable]
        public sealed class Piece
        {
            [Tooltip("Item id, e.g. helmet.combat.")]
            public string ItemId;

            [Tooltip("Hangs on Bone, at its origin. None for a piece that is a body mesh.")]
            public GameObject Prefab;

            [Tooltip("The same worn out. None = it always looks whole.")]
            public GameObject Broken;

            public HumanBodyBones Bone = HumanBodyBones.LastBone;

            [Tooltip("Worn instead of the body's own mesh, on the same bones.")]
            public Mesh Body;

            public Mesh BrokenBody;

            [Tooltip("The model's own hat makes room for it.")]
            public bool HidesHat;
        }

        public Piece[] Pieces = Array.Empty<Piece>();

        [Tooltip("On the upper chest while weapons hang on the back and no backpack does.")]
        public GameObject Harness;

        [Tooltip("On the right thigh while a sidearm is carried.")]
        public GameObject Holster;

        [Tooltip("The body mesh the vests were made from: another one keeps its own.")]
        public Mesh FitsBody;

        [Tooltip("The same body, cheaper to bend (SlimMesh). None = the model's own.")]
        public Mesh OwnBody;

        [Tooltip("Objects of the model that are never shown with this set: the pack it is built with.")]
        public string[] StockPack = Array.Empty<string>();

        public string[] StockHat = Array.Empty<string>();

        /// <summary>The asset id of the wear set of a character: <c>wear.character.player</c>.</summary>
        public static string IdOf(string characterId) => "wear." + characterId;

        public Piece Find(string itemId)
        {
            foreach (var piece in Pieces)
            {
                if (!string.IsNullOrEmpty(itemId) && string.Equals(piece.ItemId, itemId, StringComparison.Ordinal))
                {
                    return piece;
                }
            }

            return null;
        }
    }

    /// <summary>What somebody wears, by item id (null = nothing there). Worn out = still on, but it stops nothing any more.</summary>
    public struct WornLook : IEquatable<WornLook>
    {
        public string Helmet, Vest, Pack;
        public bool HelmetBroken, VestBroken;

        public bool Equals(WornLook o) => Helmet == o.Helmet && Vest == o.Vest && Pack == o.Pack && HelmetBroken == o.HelmetBroken && VestBroken == o.VestBroken;

        public override bool Equals(object obj) => obj is WornLook other && Equals(other);

        public override int GetHashCode() => (Helmet, Vest, Pack, HelmetBroken, VestBroken).GetHashCode();
    }
}
