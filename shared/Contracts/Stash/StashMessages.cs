using System;
using Game.Contracts.Items;

namespace Game.Contracts.Stash
{
    /// <summary>Answer of <c>GET</c> <see cref="Api.ApiRoutes.Stash"/>.</summary>
    [Serializable]
    public class StashResponse
    {
        /// <summary>How many slots it has; one stack or thing per slot.</summary>
        public int slots;

        /// <summary>What is in it, by slot.</summary>
        public ItemDto[] items;
    }

    /// <summary>Body of <c>POST</c> <see cref="Api.ApiRoutes.StashDeposit"/> and <see cref="Api.ApiRoutes.StashWithdraw"/>.</summary>
    [Serializable]
    public class StashMoveRequest
    {
        /// <summary>The character that gives or gets the item. Nobody of the account may be in the world.</summary>
        public string characterId;

        /// <summary>The item to move, whole.</summary>
        public string itemId;
    }

    /// <summary>Answer of a deposit or withdrawal. Repeating one that was already done gives the same answer.</summary>
    [Serializable]
    public class StashMoveResponse
    {
        /// <summary>The item in its new place.</summary>
        public ItemDto item;
    }
}
