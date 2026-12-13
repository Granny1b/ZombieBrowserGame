using System.Collections.Generic;
using System.Globalization;
using FishNet.Connection;
using FishNet.Managing;
using FishNet.Managing.Scened;
using FishNet.Object;
using UnityEngine;

namespace Game.Net.FishNet
{
    /// <summary>
    /// Server: spawns one player object per client as soon as the client is ready (has loaded the start scene),
    /// owned by that client. FishNet despawns it by itself when the client disconnects
    /// (NetworkObject "prevent despawn on disconnect" stays off); this component logs that despawn, so server logs
    /// show that a dropped client left nothing behind.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class FishNetPlayerSpawner : MonoBehaviour
    {
        [SerializeField] private NetworkObject _playerPrefab;
        [SerializeField] private Transform[] _spawnPoints = new Transform[0];

        [Tooltip("Random offset around the spawn point so players spawning together do not overlap, metres.")]
        [SerializeField] private float _spawnSpread = 3f;

        private NetworkManager _networkManager;
        private SceneManager _sceneManager;
        private int _nextSpawnPoint;

        // Player object id -> owning client id, to log the despawn (the owner is already cleared by then).
        private readonly Dictionary<int, int> _players = new Dictionary<int, int>();
        private bool _watchingDespawns;

        /// <summary>Spawned player objects (server).</summary>
        public int PlayerCount => _players.Count;

        private void Awake()
        {
            _networkManager = GetComponent<NetworkManager>();
            _sceneManager = GetComponent<SceneManager>(); // NetworkManager.SceneManager is only set in its own Awake
        }

        private void OnEnable()
        {
            if (_sceneManager != null)
            {
                _sceneManager.OnClientLoadedStartScenes += OnClientLoadedStartScenes;
            }
        }

        private void OnDisable()
        {
            if (_sceneManager != null)
            {
                _sceneManager.OnClientLoadedStartScenes -= OnClientLoadedStartScenes;
            }

            if (_watchingDespawns && _networkManager != null && _networkManager.ServerManager != null)
            {
                _networkManager.ServerManager.Objects.OnSpawnedRemove -= OnSpawnedRemove;
                _networkManager.ServerManager.Objects.OnSpawnedClear -= OnSpawnedClear;
            }

            _watchingDespawns = false;
        }

        private void OnClientLoadedStartScenes(NetworkConnection connection, bool asServer)
        {
            if (!asServer)
            {
                return;
            }

            if (_playerPrefab == null)
            {
                Debug.LogError("[Net] FishNetPlayerSpawner has no player prefab. Regenerate the scene.");
                return;
            }

            if (!_watchingDespawns)
            {
                // ServerObjects exists once the NetworkManager is initialised, which is true by the first client.
                _networkManager.ServerManager.Objects.OnSpawnedRemove += OnSpawnedRemove;
                _networkManager.ServerManager.Objects.OnSpawnedClear += OnSpawnedClear;
                _watchingDespawns = true;
            }

            GetSpawnPose(out var position, out var rotation);
            var player = _networkManager.GetPooledInstantiated(_playerPrefab, position, rotation, true);
            _networkManager.ServerManager.Spawn(player, connection);
            _players[player.ObjectId] = connection.ClientId;
            Debug.Log($"[Net] spawned player (object {player.ObjectId}) for client {connection.ClientId} at " +
                      $"({position.x.ToString("0.0", CultureInfo.InvariantCulture)}, " +
                      $"{position.y.ToString("0.0", CultureInfo.InvariantCulture)}, " +
                      $"{position.z.ToString("0.0", CultureInfo.InvariantCulture)})");
        }

        private void OnSpawnedRemove(int objectId, NetworkObject networkObject)
        {
            if (_players.Remove(objectId, out var clientId))
            {
                Debug.Log($"[Net] despawned player (object {objectId}) of client {clientId}; {_players.Count} player(s) left");
            }
        }

        private void OnSpawnedClear() => _players.Clear(); // server stopped: everything was destroyed

        private void GetSpawnPose(out Vector3 position, out Quaternion rotation)
        {
            position = Vector3.zero;
            rotation = Quaternion.identity;
            if (_spawnPoints != null && _spawnPoints.Length > 0)
            {
                var point = _spawnPoints[_nextSpawnPoint++ % _spawnPoints.Length];
                if (point != null)
                {
                    position = point.position;
                    rotation = Quaternion.Euler(0f, point.eulerAngles.y, 0f);
                }
            }

            var offset = Random.insideUnitCircle * _spawnSpread;
            position += new Vector3(offset.x, 0.05f, offset.y);
        }
    }
}
