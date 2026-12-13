using System.Collections.Generic;
using FishNet.Managing;
using FishNet.Managing.Server;
using FishNet.Managing.Timing;
using FishNet.Object;
using FishNet.Transporting;
using UnityEngine;

namespace Game.Net.FishNet
{
    /// <summary>
    /// Server only: spawns <see cref="ServerStartOptions.Dummies"/> server-owned load dummies when the server starts
    /// (<c>-dummies N</c> / <c>GAMESERVER_DUMMIES</c>) and moves them every tick with <see cref="LoadDummyWalker"/>.
    /// The dummy prefab's NetworkTransform sends the movement to the clients that observe it (grid condition).
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class FishNetLoadDummies : MonoBehaviour
    {
        [SerializeField] private NetworkObject _dummyPrefab;

        [Tooltip("Dummies stay within -extent..+extent metres on X and Z (inside the map walls).")]
        [SerializeField] private float _areaHalfExtent = 190f;

        private readonly List<NetworkObject> _dummies = new List<NetworkObject>();
        private readonly List<LoadDummyWalker> _walkers = new List<LoadDummyWalker>();

        private NetworkManager _networkManager;
        private ServerManager _serverManager;
        private TimeManager _timeManager;

        /// <summary>Spawned dummies that still exist.</summary>
        public int Count => _dummies.Count;

        private void Awake()
        {
            // Taken from the object: NetworkManager's properties are only set in its own Awake.
            _networkManager = GetComponent<NetworkManager>();
            _serverManager = GetComponent<ServerManager>();
            _timeManager = GetComponent<TimeManager>();
        }

        private void OnEnable()
        {
            if (_serverManager != null)
            {
                _serverManager.OnServerConnectionState += OnServerConnectionState;
            }

            if (_timeManager != null)
            {
                _timeManager.OnTick += OnTick;
            }
        }

        private void OnDisable()
        {
            if (_serverManager != null)
            {
                _serverManager.OnServerConnectionState -= OnServerConnectionState;
            }

            if (_timeManager != null)
            {
                _timeManager.OnTick -= OnTick;
            }
        }

        private void OnServerConnectionState(ServerConnectionStateArgs args)
        {
            // Multipass reports each transport: spawn once, when the first one is up.
            if (args.ConnectionState == LocalConnectionState.Started && _dummies.Count == 0)
            {
                SpawnDummies(NetServices.Launch?.Server.Dummies ?? 0);
            }
            else if (!_serverManager.IsAnyServerStarted())
            {
                // FishNet already destroyed every spawned object when the server stopped.
                _dummies.Clear();
                _walkers.Clear();
            }
        }

        private void SpawnDummies(int count)
        {
            if (count <= 0)
            {
                return;
            }

            if (_dummyPrefab == null)
            {
                Debug.LogError("[Net] FishNetLoadDummies has no dummy prefab. Regenerate the scene.");
                return;
            }

            for (var i = 0; i < count; i++)
            {
                var walker = new LoadDummyWalker(seed: 1000 + i, _areaHalfExtent);
                var dummy = _networkManager.GetPooledInstantiated(_dummyPrefab, walker.Position,
                    Quaternion.Euler(0f, walker.Yaw, 0f), true);
                dummy.name = $"{_dummyPrefab.name}_{i:000}";
                _serverManager.Spawn(dummy); // no owner: the server controls it
                _dummies.Add(dummy);
                _walkers.Add(walker);
            }

            Debug.Log($"[Net] spawned {count} load dummies (grid interest, {NetInterest.CrowdGridCellSize} m cells)");
        }

        private void OnTick()
        {
            if (_dummies.Count == 0)
            {
                return;
            }

            var dt = (float)_timeManager.TickDelta;
            for (var i = _dummies.Count - 1; i >= 0; i--)
            {
                var dummy = _dummies[i];
                if (dummy == null || !dummy.IsSpawned)
                {
                    _dummies.RemoveAt(i);
                    _walkers.RemoveAt(i);
                    continue;
                }

                var walker = _walkers[i];
                walker.Step(dt);
                dummy.transform.SetPositionAndRotation(walker.Position, Quaternion.Euler(0f, walker.Yaw, 0f));
            }
        }
    }
}
