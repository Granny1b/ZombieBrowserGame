using System;
using Game.Social;
using UnityEngine;

namespace Game.Net.FishNet.Party
{
    /// <summary>Server: puts new characters of a party beside the first of them (<see cref="PartyStarts"/>).</summary>
    internal sealed class PartyStart
    {
        private const float PersonHeight = 1f; // what is looked along between two places
        private const float Elbow = 0.9f; // closer than this two bodies push each other

        private readonly PartyStarts _starts = new PartyStarts();
        private readonly PlayerDirectory _players;
        private readonly FishNetPlayerSpawner _spawner;
        private readonly Func<int, Vector3?> _feetOf = FeetOf;
        private uint _tick;

        public PartyStart(PlayerDirectory players, FishNetPlayerSpawner spawner)
        {
            (_players, _spawner) = (players, spawner);
            _players.Joined += _starts.Joined;
            _players.Gone += _starts.Gone;
        }

        public void End()
        {
            _players.Joined -= _starts.Joined;
            _players.Gone -= _starts.Gone;
        }

        public void Tick(uint tick)
        {
            _tick = tick;
            _starts.Look(_players, tick, _feetOf);
        }

        public (Vector3 Feet, float Yaw)? Choose(int clientId)
        {
            if (!_players.TryGetClient(clientId, out var player) ||
                FishNetInventory.Server != null && FishNetInventory.Server.TryGetPlace(clientId, out _, out _, out _))
            {
                return null; // who goes on with an old life, only not where it was, does not begin one
            }

            _starts.Look(_players, _tick, _feetOf); // the one before may have come in this very tick
            if (!_starts.Ask(player, _tick, out var first) || !TryFindBeside(first, out var feet))
            {
                return null;
            }

            Debug.Log($"[Party] client {clientId} begins beside its party");
            var towards = first - feet;
            return (feet, Mathf.Atan2(towards.x, towards.z) * Mathf.Rad2Deg);
        }

        private static Vector3? FeetOf(int entityId) =>
            FishNetPredictedMotor.TryGetSpawned(entityId, out var motor) ? motor.State.Position : (Vector3?)null;

        /// <summary>On the same floor, nothing in between, not in the water and not in somebody else.</summary>
        private bool TryFindBeside(Vector3 first, out Vector3 feet)
        {
            var from = first + Vector3.up * PersonHeight;
            for (var i = 0; i < 24; i++)
            {
                var offset = Quaternion.Euler(0f, i * 45f, 0f) * Vector3.forward * (1.5f + 0.75f * (i / 8));
                if (Physics.Linecast(from, from + offset, GameLayers.LevelMask, QueryTriggerInteraction.Ignore) ||
                    !_spawner.TryStandAgain(first + offset, out feet) || Mathf.Abs(feet.y - first.y) > 1.5f ||
                    MapInfo.Active != null && feet.y < MapInfo.Active.DrownHeight || IsTaken(feet))
                {
                    continue;
                }

                return true;
            }

            feet = first;
            return false;
        }

        private static bool IsTaken(Vector3 feet)
        {
            foreach (var motor in FishNetPredictedMotor.Spawned)
            {
                if ((motor.State.Position - feet).sqrMagnitude < Elbow * Elbow)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
