using System.Collections.Generic;
using UnityEngine;

namespace Game.Net.Combat
{
    /// <summary>
    /// Where a dead player comes back (ADR 005 W10, <see cref="RespawnRule"/> in the combat rules). Pure, so the choice
    /// is tested without a server: <see cref="RespawnRule.FarthestFromKiller"/> takes the spawn point with the largest
    /// horizontal distance to the killer (the lowest index on a tie; without a known killer the rotating index);
    /// <see cref="RespawnRule.Random"/> takes the index the caller drew. The server adds its usual small random offset.
    /// </summary>
    public static class RespawnPoints
    {
        /// <summary>
        /// The index into <paramref name="points"/> (-1 when empty). <paramref name="killer"/> is the killer's position
        /// when <paramref name="hasKiller"/>; <paramref name="fallbackIndex"/> is used for the random rule and when no
        /// killer is known (wrapped into range).
        /// </summary>
        public static int Choose(RespawnRule rule, IReadOnlyList<Vector3> points, bool hasKiller, Vector3 killer,
            int fallbackIndex)
        {
            var count = points?.Count ?? 0;
            if (count == 0)
            {
                return -1;
            }

            var wrapped = ((fallbackIndex % count) + count) % count;
            if (rule != RespawnRule.FarthestFromKiller || !hasKiller)
            {
                return wrapped;
            }

            var best = 0;
            var bestDistance = -1f;
            for (var i = 0; i < count; i++)
            {
                var dx = points[i].x - killer.x;
                var dz = points[i].z - killer.z;
                var distance = dx * dx + dz * dz;
                if (distance > bestDistance)
                {
                    best = i;
                    bestDistance = distance;
                }
            }

            return best;
        }

        /// <summary>The death screen time in whole server ticks (at least one tick), from the rules' milliseconds.</summary>
        public static int DelayTicks(in CombatRulesSettings rules) =>
            Mathf.Max(1, CombatUnits.MsToTicks(rules.DeathScreenMs));
    }

    /// <summary>What <see cref="DevLoadoutGate.Offer"/> decided about one dev weapon request.</summary>
    public enum DevLoadoutDecision : byte
    {
        /// <summary>Stored: the client's spawns and respawns get the weapon in their starter kit.</summary>
        Accepted = 0,

        /// <summary>The server was not started with <c>-allowDevLoadout</c> (the default): ignored.</summary>
        Disabled = 1,

        /// <summary>The connection already sent one (accepted or not), or its player already spawned: ignored.</summary>
        Late = 2,

        /// <summary>The index is not a catalog weapon: the plain kit.</summary>
        NotInCatalog = 3,
    }

    /// <summary>
    /// The server's gate for the bots' dev weapon requests (<c>-botWeapon</c>, ADR 005 round 2; review: a client must
    /// never pick its own loadout on a real server, root rule 1). Pure, so the rules are tested without a server:
    /// <list type="bullet">
    /// <item>Only a server that allows it (<c>-allowDevLoadout</c>, or an editor host) accepts anything.</item>
    /// <item>One request per connection, before its first spawn: later or repeated ones are ignored.</item>
    /// <item>Every ignored request is counted (<see cref="Ignored"/>), never logged per message, so a client sending them
    /// in a loop cannot fill the server log.</item>
    /// </list>
    /// No allocation per message (the sets keep their capacity).
    /// </summary>
    public sealed class DevLoadoutGate
    {
        private readonly HashSet<int> _done = new HashSet<int>();
        private readonly Dictionary<int, int> _weapons = new Dictionary<int, int>();

        public DevLoadoutGate(bool allowed)
        {
            Allowed = allowed;
        }

        /// <summary>Whether this server honours dev weapon requests at all.</summary>
        public bool Allowed { get; }

        /// <summary>Requests stored since start.</summary>
        public int Accepted { get; private set; }

        /// <summary>Requests ignored since start (disabled, late, repeated, not in the catalog).</summary>
        public int Ignored { get; private set; }

        /// <summary>A request of client <paramref name="clientId"/> for catalog index <paramref name="weaponIndex"/>.</summary>
        /// <param name="isCatalogWeapon">Whether the index names a weapon of the server's catalog.</param>
        public DevLoadoutDecision Offer(int clientId, int weaponIndex, bool isCatalogWeapon)
        {
            if (!Allowed)
            {
                Ignored++;
                return DevLoadoutDecision.Disabled;
            }

            if (!_done.Add(clientId))
            {
                Ignored++;
                return DevLoadoutDecision.Late;
            }

            if (!isCatalogWeapon)
            {
                Ignored++;
                return DevLoadoutDecision.NotInCatalog;
            }

            _weapons[clientId] = weaponIndex;
            Accepted++;
            return DevLoadoutDecision.Accepted;
        }

        /// <summary>The client's player spawned: requests after this are late.</summary>
        public void OnSpawned(int clientId) => _done.Add(clientId);

        /// <summary>The stored weapon of <paramref name="clientId"/>, if any (every spawn and respawn of that connection).</summary>
        public bool TryGet(int clientId, out int weaponIndex) => _weapons.TryGetValue(clientId, out weaponIndex);

        /// <summary>The client disconnected (client ids are reused by later connections).</summary>
        public void Forget(int clientId)
        {
            _done.Remove(clientId);
            _weapons.Remove(clientId);
        }
    }
}
