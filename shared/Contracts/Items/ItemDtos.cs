using System;

namespace Game.Contracts.Items
{
    /// <summary>Who owns an item (root rule 3), or that it does not exist.</summary>
    public static class ItemOwners
    {
        /// <summary>The item does not exist (before it was made, after it was used up).</summary>
        public const string None = "none";

        /// <summary>The world of the game server that sends it: ground, crates, bodies.</summary>
        public const string World = "world";

        /// <summary>A character; <see cref="ItemStateDto.ownerId"/> is its id.</summary>
        public const string Character = "character";

        /// <summary>An account's stash; <see cref="ItemStateDto.ownerId"/> is the account id.</summary>
        public const string Stash = "stash";
    }

    /// <summary>Where a character keeps an item. Empty for the world and the stash.</summary>
    public static class ItemContainers
    {
        /// <summary>The seven equipment slots, numbered as <c>EquipSlot</c> (ADR 007 I2).</summary>
        public const string Equipment = "equipment";

        /// <summary>The backpack slots, base slots first.</summary>
        public const string Backpack = "backpack";
    }

    /// <summary>Why an item changed: the <c>ItemChangeReason</c> of ADR 007 I10 as text, plus what only the API does.</summary>
    public static class ItemReasons
    {
        /// <summary>Loot appeared in the world.</summary>
        public const string LootSpawn = "loot_spawn";

        /// <summary>The kit of a new life. The only way something new appears on a character.</summary>
        public const string StarterKit = "starter_kit";

        /// <summary>Taken from the world.</summary>
        public const string Pickup = "pickup";

        /// <summary>Put on the ground.</summary>
        public const string Drop = "drop";

        /// <summary>Moved, merged or swapped, also to and from the stash.</summary>
        public const string Move = "move";

        /// <summary>Part of a stack became a stack of its own.</summary>
        public const string Split = "split";

        /// <summary>Rounds went from stacks into a weapon.</summary>
        public const string Loaded = "loaded";

        /// <summary>Rounds went from a weapon into stacks.</summary>
        public const string Unloaded = "unloaded";

        /// <summary>Rounds were fired.</summary>
        public const string Fired = "fired";

        /// <summary>Units were used up (a bandage).</summary>
        public const string Used = "used";

        /// <summary>Armor took a hit.</summary>
        public const string Worn = "worn";

        /// <summary>Went to the body of a dead character.</summary>
        public const string Death = "death";

        /// <summary>Lay in the world too long.</summary>
        public const string Expired = "expired";

        /// <summary>API only: lay in the world of a game server that stopped.</summary>
        public const string ServerStopped = "server_stopped";

        /// <summary>
        /// Went from one character's backpack to another's in a trade both agreed to (ADR 021). The traded items of one trade
        /// name each other in a ring through <c>relatedId</c>. An API that does not know it leaves it out of
        /// <see cref="GameServer.StartRunResponse.reasons"/>, and then the game server does not trade.
        /// </summary>
        public const string Trade = "trade";

        /// <summary>
        /// A part was used up and sits on a weapon now (ADR 034): the weapon's <c>attachments</c> changed. Like
        /// <see cref="Trade"/>, only for an API that lists it.
        /// </summary>
        public const string Fit = "fit";

        /// <summary>A part came off a weapon and is an item of its own, with a new UUID (ADR 034). Listed together with <see cref="Fit"/>.</summary>
        public const string Unfit = "unfit";
    }

    /// <summary>An item at one moment: owner, place and amounts. Compared field by field with what the API has.</summary>
    [Serializable]
    public class ItemStateDto
    {
        /// <summary>One of <see cref="ItemOwners"/>. With <see cref="ItemOwners.None"/> every other field is left empty.</summary>
        public string owner;

        /// <summary>The character id or account id; empty for the world.</summary>
        public string ownerId;

        /// <summary>One of <see cref="ItemContainers"/>; empty unless a character owns it.</summary>
        public string container;

        /// <summary>The slot in the container or in the stash; 0 in the world.</summary>
        public int slot;

        /// <summary>Units in the stack, at least 1.</summary>
        public int quantity;

        /// <summary>Wear left; 0 for things that do not wear.</summary>
        public int durability;

        /// <summary>The ammo in the weapon; empty when <see cref="loadedRounds"/> is 0.</summary>
        public string loadedAmmoId;

        /// <summary>Rounds in the weapon.</summary>
        public int loadedRounds;

        /// <summary>
        /// The parts on the weapon (ADR 034): item ids with a comma between them, in the order of their places. Empty = none.
        /// Null = the sender does not know of parts: what is stored stays.
        /// </summary>
        public string attachments;
    }

    /// <summary>A stored item of one character or stash.</summary>
    [Serializable]
    public class ItemDto
    {
        /// <summary>The item's UUID.</summary>
        public string itemId;

        /// <summary>What it is, for example <c>weapon.ar_carbine</c>.</summary>
        public string definitionId;

        /// <summary>One of <see cref="ItemContainers"/>; empty in the stash.</summary>
        public string container;

        /// <summary>The slot in the container or in the stash.</summary>
        public int slot;

        /// <summary>Units in the stack.</summary>
        public int quantity;

        /// <summary>Wear left.</summary>
        public int durability;

        /// <summary>The ammo in the weapon; empty when <see cref="loadedRounds"/> is 0.</summary>
        public string loadedAmmoId;

        /// <summary>Rounds in the weapon.</summary>
        public int loadedRounds;

        /// <summary>The parts on the weapon: item ids with a comma between them, in the order of their places. Empty = none.</summary>
        public string attachments;
    }
}
