using System;

namespace Game.Inventory
{
    /// <summary>What an item is, for rules and UI (ADR 007 I1).</summary>
    public enum ItemCategory : byte
    {
        Misc = 0,
        Weapon = 1,
        Ammo = 2,
        Armor = 3,
        Helmet = 4,
        Backpack = 5,
        Medical = 6,
        Food = 7,

        /// <summary>Water and the like (ADR 023 D10). Ids <c>drink.*</c>.</summary>
        Drink = 8,

        /// <summary>A part for a weapon (ADR 034). Ids <c>attachment.*</c>.</summary>
        Attachment = 9,
    }

    /// <summary>
    /// The equipment slots. The first four are in the order of <c>Game.Net.Combat.WeaponSlot</c>, so the netcode round can
    /// map them by number.
    /// </summary>
    public enum EquipSlot : byte
    {
        Primary = 0,
        Secondary = 1,
        Sidearm = 2,
        Melee = 3,
        Armor = 4,
        Helmet = 5,
        Backpack = 6,
    }

    /// <summary>The equipment slots an item fits (bit n = <see cref="EquipSlot"/> n).</summary>
    [Flags]
    public enum EquipSlotFlags : byte
    {
        None = 0,
        Primary = 1 << EquipSlot.Primary,
        Secondary = 1 << EquipSlot.Secondary,
        Sidearm = 1 << EquipSlot.Sidearm,
        Melee = 1 << EquipSlot.Melee,
        Armor = 1 << EquipSlot.Armor,
        Helmet = 1 << EquipSlot.Helmet,
        Backpack = 1 << EquipSlot.Backpack,
        LongGun = Primary | Secondary,
    }

    /// <summary>Where items can be (ADR 007 I2).</summary>
    public enum ContainerKind : byte
    {
        Equipment = 0,
        Backpack = 1,
        Crate = 2,
        Body = 3,

        /// <summary>Everything lying on the ground: one per server, grows as needed.</summary>
        Ground = 4,

        /// <summary>The stash of a character's account, here as long as the character is (ADR 020 Z2).</summary>
        Stash = 5,
    }

    /// <summary>The three owners of root rule 3.</summary>
    public enum OwnerKind : byte
    {
        World = 0,
        Character = 1,
        Stash = 2,
    }

    /// <summary>Why a request did nothing. <see cref="None"/> = it was done.</summary>
    public enum InventoryError : byte
    {
        None = 0,
        UnknownCharacter,
        UnknownContainer,

        /// <summary>The item no longer exists or is not where the request needs it (somebody else was first).</summary>
        ItemGone,

        /// <summary>The item or the target belongs to another character.</summary>
        NotYours,

        InvalidAmount,
        InvalidSlot,

        /// <summary>The item does not fit this equipment slot.</summary>
        WrongSlot,

        SlotOccupied,
        StackFull,
        NoSpace,
        TooHeavy,
        NothingToDo,
        NotAWeapon,
        WrongAmmo,
        NoAmmo,
        MagazineFull,
        NotUsable,

        /// <summary>A bug: the operation would have duplicated or lost something. It was undone; log it.</summary>
        Internal,

        // ---- Appended: the numbers are on the wire.

        /// <summary>This part does not go on this weapon, or it is no part (ADR 034).</summary>
        DoesNotFit,
    }

    /// <summary>The owner of a container and of everything in it.</summary>
    public readonly struct ItemOwner : IEquatable<ItemOwner>
    {
        public readonly OwnerKind Kind;

        /// <summary>The character, or the account of a stash; empty for the world.</summary>
        public readonly Guid Id;

        private ItemOwner(OwnerKind kind, Guid id)
        {
            Kind = kind;
            Id = id;
        }

        public static ItemOwner World => default;

        public static ItemOwner Character(Guid id) => new ItemOwner(OwnerKind.Character, id);

        public static ItemOwner Stash(Guid account) => new ItemOwner(OwnerKind.Stash, account);

        public bool IsCharacter(Guid id) => Kind == OwnerKind.Character && Id == id;

        public bool Equals(ItemOwner other) => Kind == other.Kind && Id == other.Id;

        public override bool Equals(object obj) => obj is ItemOwner other && Equals(other);

        public override int GetHashCode() => Id.GetHashCode() ^ (int)Kind;

        public override string ToString() => Kind == OwnerKind.World ? "world" : $"{Kind}:{Id}";
    }

    /// <summary>One slot of one container. Container ids are valid for one server run only.</summary>
    public readonly struct SlotAddress : IEquatable<SlotAddress>
    {
        /// <summary>Container id, 1 and up; 0 = nowhere.</summary>
        public readonly int Container;

        public readonly int Slot;

        public SlotAddress(int container, int slot)
        {
            Container = container;
            Slot = slot;
        }

        public bool IsNowhere => Container == 0;

        public bool Equals(SlotAddress other) => Container == other.Container && Slot == other.Slot;

        public override bool Equals(object obj) => obj is SlotAddress other && Equals(other);

        public override int GetHashCode() => unchecked(Container * 397 ^ Slot);

        public override string ToString() => IsNowhere ? "nowhere" : $"{Container}[{Slot}]";
    }
}
