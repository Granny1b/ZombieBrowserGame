using System.Collections.Generic;
using System.Linq;
using Game.DevTools.Editor;
using Game.Inventory.Server;
using Game.Net;
using Game.Player;
using UnityEngine;

namespace Game.Inventory.Editor
{
    /// <summary>
    /// Finds loot spots that would give no loot, or loot that nobody can take. The game says nothing about most of these: the
    /// loot just lies there and the spot never fills again. Works on the colliders of the open scene.
    /// </summary>
    public static class LootSpotCheck
    {
        public readonly struct Problem
        {
            public readonly LootSpot Spot;
            public readonly string Text;

            public Problem(LootSpot spot, string text)
            {
                Spot = spot;
                Text = text;
            }
        }

        /// <summary>Cells of the inventory screen: what is in more places than this cannot be seen.</summary>
        public const int MaxCrateSlots = 42;

        /// <summary>How far a crate may be off the ground. It stays where it is put; loot on the ground falls down.</summary>
        private const float CrateOffGround = 0.15f;

        // The server looks for the floor from this height above a spot.
        private const float AboveSpot = 0.5f;
        private static readonly float[] StandingDistances = { 0f, 0.6f, 1.1f, 1.6f, 2.1f };

        public static List<Problem> Check(IEnumerable<LootSpot> spots, ICollection<string> tables, float drownHeight)
        {
            Physics.SyncTransforms(); // an object that was just moved
            return spots.SelectMany(spot => SettingProblems(spot, tables).Concat(StructureProblems(spot)).Concat(PlaceProblems(spot, drownHeight))
                .Select(text => new Problem(spot, text))).ToList();
        }

        /// <summary>What no build may have (ADR 012 E4), with the name of the spot.</summary>
        public static List<string> BuildProblems(IEnumerable<LootSpot> spots, ICollection<string> tables) =>
            spots.SelectMany(spot => SettingProblems(spot, tables).Concat(StructureProblems(spot))
                .Select(text => $"Loot spot '{spot.name}': {text}")).ToList();

        /// <summary>Why a server must not be built from one of our maps with these spots, or null.</summary>
        /// <param name="saved">The layout of the map, null when there is none.</param>
        public static string MapProblem(IReadOnlyList<LootLayout.Spot> spots, LootLayout saved)
        {
            if (spots.Count == 0)
            {
                return "this map has no loot spots. Place some with Tools > Loot Editor, or create the map again.";
            }

            return saved != null && !LootLayout.Same(spots, saved.Spots)
                ? "the loot spots in this map are not the saved ones. Open the map, choose which ones to keep and save it, or create the map again."
                : null;
        }

        private static IEnumerable<string> SettingProblems(LootSpot spot, ICollection<string> tables)
        {
            if (!tables.Contains(spot.TableId))
            {
                yield return $"there is no loot list '{spot.TableId}'. Choose what drops here.";
            }

            if (spot.Tier < 1 || spot.Tier > LootCatalog.TierCount)
            {
                yield return $"there is no kind of area {spot.Tier}. Choose a kind of area.";
            }
        }

        /// <summary>What works in the editor but not in the real game: there, 'World' keeps its colliders only, and players get no spots.</summary>
        private static IEnumerable<string> StructureProblems(LootSpot spot)
        {
            if (spot.transform.root.name == "World")
            {
                yield return "it is inside 'World', and the real game removes it there. Drag it onto 'Loot' in the Hierarchy window.";
            }

            if (!LootLayout.IsAlone(spot))
            {
                yield return "it shares its object with something else, and players would not see that. Make a new spot instead.";
            }
        }

        private static IEnumerable<string> PlaceProblems(LootSpot spot, float drownHeight)
        {
            if (spot.CrateSlots > MaxCrateSlots)
            {
                yield return $"a crate can have {MaxCrateSlots} places at most.";
            }

            if (!spot.gameObject.activeInHierarchy)
            {
                yield return "it is switched off, so it never has loot. Switch it on in the Inspector (the box next to its name).";
            }

            var at = spot.transform.position;
            if (at.y < drownHeight)
            {
                yield return "it is under water.";
                yield break;
            }

            if (!Floor(at + Vector3.up * AboveSpot, AboveSpot + 1f, out var floor))
            {
                yield return "there is no ground just below it. Use 'Drop to the ground'.";
                yield break;
            }

            var isCrate = spot.CrateSlots > 0;
            var off = at.y - floor.y;
            if (isCrate && Mathf.Abs(off) > CrateOffGround)
            {
                yield return (off > 0f ? $"the crate floats {off:0.0} m above the ground." : $"the crate is {-off:0.0} m into the ground.") +
                             " Use 'Drop to the ground'.";
            }

            var loot = isCrate ? at : floor;
            if (Physics.CheckSphere(loot + Vector3.up * 0.25f, 0.1f, GameLayers.LevelMask, QueryTriggerInteraction.Ignore))
            {
                yield return "it is inside a wall or another object.";
            }
            else if (!CanBeTaken(loot, drownHeight))
            {
                yield return "nobody can stand close enough to take it.";
            }
        }

        /// <summary>Is there a place around it where a standing player has room and can reach it?</summary>
        private static bool CanBeTaken(Vector3 loot, float drownHeight)
        {
            foreach (var distance in StandingDistances)
            {
                for (var angle = 0f; angle < (distance > 0f ? 360f : 1f); angle += 30f)
                {
                    var beside = loot + Quaternion.Euler(0f, angle, 0f) * Vector3.forward * distance;
                    if (Floor(beside + Vector3.up * 1.2f, 3f, out var feet) && feet.y >= drownHeight && HasRoom(feet) &&
                        InventoryReach.InReach(feet, HitboxLayout.Eye(feet, Posture.Stand), loot, InventoryReach.ClientMetres))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool HasRoom(Vector3 feet)
        {
            var body = CharacterMovementDefinition.DefaultStandCapsule;
            // The lower end is lifted a little: a slope or a small step is no wall.
            return !Physics.CheckCapsule(feet + Vector3.up * (body.Radius + 0.2f), feet + Vector3.up * (body.Height - body.Radius),
                body.Radius, GameLayers.LevelMask, QueryTriggerInteraction.Ignore);
        }

        /// <summary>The place for a spot where somebody clicks in the Scene view. A click on a wall means the floor in front of it.</summary>
        public static bool PlaceUnder(Ray mouse, out Vector3 place)
        {
            place = default;
            if (!Physics.Raycast(mouse, out var hit, 2000f, GameLayers.LevelMask, QueryTriggerInteraction.Ignore))
            {
                return false;
            }

            place = hit.point;
            return hit.normal.y > 0.5f || Floor(hit.point + hit.normal * 0.4f, 50f, out place);
        }

        /// <summary>The ground under a spot, or the nearest one above it when it is below the ground.</summary>
        public static bool FindGround(Vector3 spot, out Vector3 ground)
        {
            if (Floor(spot + Vector3.up * AboveSpot, 50f, out ground))
            {
                return true;
            }

            var above = Physics.RaycastAll(spot + Vector3.up * 100f, Vector3.down, 100f, GameLayers.LevelMask, QueryTriggerInteraction.Ignore);
            if (above.Length > 0)
            {
                ground = above.OrderBy(h => h.point.y).First().point;
            }

            return above.Length > 0;
        }

        private static bool Floor(Vector3 from, float down, out Vector3 floor)
        {
            var found = Physics.Raycast(from, Vector3.down, out var hit, down, GameLayers.LevelMask, QueryTriggerInteraction.Ignore);
            floor = found ? hit.point : from;
            return found;
        }
    }
}
