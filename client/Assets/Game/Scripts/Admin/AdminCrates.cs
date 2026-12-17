using System;
using System.Collections.Generic;
using Game.Net;
using UnityEngine;

namespace Game.Admin
{
    [Serializable]
    public struct AdminCrateItem
    {
        [Tooltip("An item id, e.g. ammo.9mm")]
        public string ItemId;

        [Min(1)] public int Amount;
    }

    [Serializable]
    public sealed class AdminCrate
    {
        [Tooltip("What the panel calls it.")]
        public string Name = string.Empty;

        public AdminCrateItem[] Items = Array.Empty<AdminCrateItem>();
    }

    /// <summary>The supply crates of the admin panel, in wire order. Loaded from <c>Resources</c> by server and clients.</summary>
    [CreateAssetMenu(menuName = "Game/Admin Crates", fileName = ResourcePath)]
    public sealed class AdminCrates : ScriptableObject
    {
        public const string ResourcePath = "AdminCrates";

        public AdminCrate[] Crates = Array.Empty<AdminCrate>();

        public static AdminCrates Load() => Resources.Load<AdminCrates>(ResourcePath);

        public uint ComputeHash()
        {
            var h = StableHash.Add(StableHash.Begin(), Crates.Length);
            foreach (var crate in Crates)
            {
                h = StableHash.Add(StableHash.Add(h, crate.Name), crate.Items.Length);
                foreach (var item in crate.Items)
                {
                    h = StableHash.Add(StableHash.Add(h, item.ItemId), item.Amount);
                }
            }

            return h;
        }

        /// <summary>Empty = fine. <paramref name="exists"/> knows the item ids.</summary>
        public List<string> Validate(Func<string, bool> exists)
        {
            var problems = new List<string>();
            if (Crates.Length > byte.MaxValue)
            {
                problems.Add("There are too many crates.");
            }

            for (var i = 0; i < Crates.Length; i++)
            {
                var crate = Crates[i];
                var name = string.IsNullOrWhiteSpace(crate.Name) ? $"Crate {i + 1}" : crate.Name;
                if (string.IsNullOrWhiteSpace(crate.Name))
                {
                    problems.Add($"{name} has no name.");
                }

                if (crate.Items.Length == 0)
                {
                    problems.Add($"{name} is empty.");
                }

                foreach (var item in crate.Items)
                {
                    if (!exists(item.ItemId))
                    {
                        problems.Add($"{name}: there is no item \"{item.ItemId}\".");
                    }
                    else if (item.Amount < 1)
                    {
                        problems.Add($"{name}: {item.ItemId} needs an amount of 1 or more.");
                    }
                }
            }

            return problems;
        }
    }
}
