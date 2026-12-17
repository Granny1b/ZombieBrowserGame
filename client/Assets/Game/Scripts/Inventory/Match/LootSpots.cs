using System;
using System.Collections.Generic;
using Game.Inventory.Server;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.Inventory.Match
{
    /// <summary>The loot markers of the map and when each gets new loot (ADR 007 I6, Q5).</summary>
    internal sealed class LootSpots
    {
        private const float KeepAwayMetres = 60f;

        private sealed class Spot
        {
            public string Table;
            public int Tier;
            public float SpreadM;
            public Vector3 Position;

            /// <summary>0 = loot on the ground.</summary>
            public int Crate;

            public int Left;
            public int Refills;
            public uint EmptySince;
        }

        private readonly List<Spot> _spots = new List<Spot>();
        private readonly Dictionary<int, int> _spotOfCrate = new Dictionary<int, int>();
        private readonly InventoryWorld _world;
        private readonly ItemContent _content;
        private LootCatalog _loot;
        private ulong _secret;
        private uint _refillTicks;
        private bool _anyoneNear;

        public LootSpots(InventoryWorld world, ItemContent content)
        {
            _world = world;
            _content = content;
        }

        public int Count => _spots.Count;

        public int Refills { get; private set; }

        /// <summary>Reads the markers. <paramref name="addCrate"/> makes a crate visible.</summary>
        public void Begin(InventoryLaunchOptions options, ulong secret, uint tickRate, Action<int, Vector3> addCrate)
        {
            _secret = secret;
            _anyoneNear = options.TestRefillS > 0f;
            _refillTicks = (uint)((_anyoneNear ? options.TestRefillS : InventoryLaunchOptions.NormalRefillS) * tickRate);
            var markers = Object.FindObjectsByType<LootSpot>(FindObjectsSortMode.None);
            var content = Object.FindFirstObjectByType<LootContent>();
            if (options.NoLoot || markers.Length == 0)
            {
                return;
            }

            if (content == null || content.Tables.Length == 0)
            {
                Debug.LogError($"[Inventory] the map has {markers.Length} loot spots but this build has no loot tables.");
                return;
            }

            _loot = new LootCatalog(_content.Catalog, LootTableDefinition.Bake(content.Tables));
            // The same order in every run, whatever order Unity finds them in.
            Array.Sort(markers, (a, b) =>
            {
                var (p, q) = (a.transform.position, b.transform.position);
                return p.x != q.x ? p.x.CompareTo(q.x) : p.z != q.z ? p.z.CompareTo(q.z) : p.y.CompareTo(q.y);
            });
            foreach (var marker in markers)
            {
                if (!_loot.Contains(marker.TableId))
                {
                    Debug.LogError($"[Inventory] loot spot '{marker.name}': there is no loot table '{marker.TableId}'.", marker);
                    continue;
                }

                // A level outside the range would stop the server's tick when the spot is filled.
                var tier = Mathf.Clamp(marker.Tier, 1, LootCatalog.TierCount);
                if (tier != marker.Tier)
                {
                    Debug.LogError($"[Inventory] loot spot '{marker.name}': there is no level {marker.Tier}, it gets level {tier}.", marker);
                }

                var spot = new Spot
                {
                    Table = marker.TableId, Tier = tier, SpreadM = marker.SpreadM, Position = marker.transform.position,
                };
                if (marker.CrateSlots > 0)
                {
                    spot.Crate = _world.AddCrate(marker.CrateSlots).Id;
                    _spotOfCrate.Add(spot.Crate, _spots.Count);
                    addCrate(spot.Crate, spot.Position);
                }

                _spots.Add(spot);
            }
        }

        /// <summary>One item of a ground spot was taken.</summary>
        public void OnTaken(int spot, uint tick)
        {
            if (--_spots[spot].Left == 0)
            {
                _spots[spot].EmptySince = tick;
            }
        }

        /// <summary>Something in a crate changed.</summary>
        public void OnCrateChanged(int container, uint tick)
        {
            if (_spotOfCrate.TryGetValue(container, out var index))
            {
                var empty = _world.FindContainer(container).IsEmpty;
                if (empty && _spots[index].Left > 0)
                {
                    _spots[index].EmptySince = tick;
                }

                _spots[index].Left = empty ? 0 : 1;
            }
        }

        /// <summary>
        /// Refills what is due. <paramref name="place"/> gets a commit and, for loot on the ground, the spot and the middle
        /// and width to spread it over.
        /// </summary>
        public void Tick(uint tick, uint tickRate, Func<Vector3, float, bool> isPlayerNear,
            Action<InventoryResult, int, Vector3, float> place)
        {
            for (var i = (int)(tick % tickRate); i < _spots.Count; i += (int)tickRate)
            {
                var spot = _spots[i];
                if (spot.Left == 0 && (spot.Refills == 0 || tick - spot.EmptySince >= _refillTicks &&
                        (_anyoneNear || !isPlayerNear(spot.Position, KeepAwayMetres))))
                {
                    Fill(i, spot, tick, place);
                }
            }
        }

        private void Fill(int index, Spot spot, uint tick, Action<InventoryResult, int, Vector3, float> place)
        {
            // The count goes up whatever comes out, so a spot never rolls the same loot twice.
            var seed = LootSeed.Of(_secret, index, spot.Refills++);
            var loot = _loot.Roll(spot.Table, spot.Tier, seed);
            Debug.Log($"[Inventory] loot spot {index} ({spot.Table}, tier {spot.Tier}) rolled {loot.Count} thing(s), seed {seed}"); // I7: repeatable
            spot.EmptySince = tick;
            if (loot.Count == 0)
            {
                return;
            }

            // Refill would join the rounds with a stack that lies somewhere else on the ground.
            var result = spot.Crate != 0 ? _world.Refill(spot.Crate, loot) : _world.Spawn(_world.Ground.Id, loot);
            if (!result.Ok)
            {
                Debug.LogError($"[Inventory] loot spot {index} ({spot.Table}) was not filled: {result.Error}");
                return;
            }

            Refills++;
            if (spot.Crate == 0)
            {
                spot.Left = result.Changes.Count;
            }

            place(result, index, spot.Position, spot.SpreadM);
        }
    }
}
