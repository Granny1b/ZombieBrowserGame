using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using FishNet.Broadcast;
using FishNet.CodeGenerating;
using FishNet.Connection;
using FishNet.Managing.Client;
using FishNet.Managing.Server;
using FishNet.Serializing;
using FishNet.Transporting;
using Game.Core;
using Game.Inventory;
using Game.Net.Combat;
using Game.Weapons;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace Game.Net.FishNet
{
    /// <summary>
    /// Server -> one client, reliable and ordered: everything it has to know about items after one tick (ADR 007 I9). The
    /// byte layout is the library-free <see cref="InventoryCodec"/>. Null after reading corrupt data.
    /// </summary>
    [UseGlobalCustomSerializer]
    public struct InventoryBroadcast : IBroadcast
    {
        /// <summary>A reused buffer: use it at once.</summary>
        public InventoryMessage Message;
    }

    /// <summary>Client -> server: one request (ADR 007 I8). Not valid after reading corrupt data.</summary>
    [UseGlobalCustomSerializer]
    public struct InventoryRequestBroadcast : IBroadcast
    {
        public InventoryRequest Request;
        public bool Valid;
    }

    internal static class InventorySerializers
    {
        private static readonly InventoryMessage Received = new InventoryMessage();

        private struct ByteWriter : IStateByteWriter
        {
            public Writer Writer;
            public void WriteByte(byte value) => Writer.WriteUInt8Unpacked(value);
        }

        private struct ByteReader : IStateByteReader
        {
            public Reader Reader;
            public int Remaining => Reader.Remaining;
            public byte ReadByte() => Reader.ReadUInt8Unpacked();
        }

        public static void WriteInventoryBroadcast(this Writer writer, InventoryBroadcast value)
        {
            var start = writer.Position;
            var adapter = new ByteWriter { Writer = writer };
            InventoryCodec.Write(ref adapter, value.Message);
            FishNetInventory.CountSent(writer.Position - start);
        }

        public static InventoryBroadcast ReadInventoryBroadcast(this Reader reader)
        {
            var adapter = new ByteReader { Reader = reader };
            return new InventoryBroadcast { Message = InventoryCodec.Read(ref adapter, Received) ? Received : null };
        }

        public static void WriteInventoryRequestBroadcast(this Writer writer, InventoryRequestBroadcast value)
        {
            var adapter = new ByteWriter { Writer = writer };
            InventoryCodec.WriteRequest(ref adapter, value.Request);
        }

        public static InventoryRequestBroadcast ReadInventoryRequestBroadcast(this Reader reader)
        {
            var adapter = new ByteReader { Reader = reader };
            var valid = InventoryCodec.ReadRequest(ref adapter, out var request);
            return new InventoryRequestBroadcast { Request = request, Valid = valid };
        }
    }

    /// <summary>
    /// The only place where items meet FishNet (ADR 007 round 2). Adds itself to the NetworkManager at start, so no scene or
    /// prefab mentions it. Server: runs <see cref="IInventoryServer"/> once per tick, after the damage of the tick (called by
    /// the session), and sends every client its own news. Client: feeds them to <see cref="ClientInventory.Local"/> and
    /// sends its requests. A player that leaves stays in the world for <see cref="LeaveSeconds"/> (Q7).
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class FishNetInventory : MonoBehaviour, IInventoryLink, IArmorSource
    {
        /// <summary>How long a player that left can still be killed and looted (ADR 007 Q7).</summary>
        public const float LeaveSeconds = 15f;

        private const string LogTag = "[Inventory]";

        private struct Leaving
        {
            public FishNetPredictedMotor Motor;
            public int ObjectId;
            public uint Until;
        }

        private static FishNetInventory _instance;

        private readonly InventoryMessage _message = new InventoryMessage();
        private readonly List<Leaving> _leaving = new List<Leaving>();
        private ClientManager _client;
        private ServerManager _serverManager;

        /// <summary>Never keep it: a server with other weapon numbers (ADR 040) brings another one.</summary>
        private static ItemContent _content => ItemContent.Active;
        private InventoryLaunchOptions _options;
        private float _leaveSeconds = LeaveSeconds;
        private IInventoryServer _server;
        private bool _clientRegistered;
        private bool _serverRegistered;
        private bool _warnedCorrupt;
        private int _left;
        private double _tickMsSum;
        private double _tickMsMax;
        private int _tickSamples;
        private static long _bytesSent;
        private static long _messagesSent;

        /// <summary>Server: the inventory of the running match; null on a client or in a build without items.</summary>
        public static IInventoryServer Server => _instance != null ? _instance._server : null;

        internal static void CountSent(int bytes)
        {
            _bytesSent += bytes;
            _messagesSent++;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            _bytesSent = _messagesSent = 0;
            var session = FindFirstObjectByType<FishNetSession>();
            if (session != null && session.GetComponent<FishNetInventory>() == null)
            {
                session.gameObject.AddComponent<FishNetInventory>();
            }
        }

        private void Awake()
        {
            _instance = this;
            _client = GetComponent<ClientManager>();
            _serverManager = GetComponent<ServerManager>();
            SharedContent.Set("items", _content != null ? _content.Hash : 0u);
            SharedContent.Set("itemMessages", InventoryCodec.Version);
            SharedContent.Set("attachments", _content != null ? _content.PartsHash : 0u);
            if (_content == null || _client == null || _serverManager == null)
            {
                Debug.LogError($"{LogTag} no item catalog or NetworkManager; items are off (Tools > Setup > Create Item Content).");
                return;
            }

            var warnings = new List<string>();
            _options = InventoryLaunchOptions.Parse(Environment.GetCommandLineArgs(), warnings);
            foreach (var warning in warnings)
            {
                Debug.LogWarning($"{LogTag} {warning}");
            }
        }

        private void OnEnable()
        {
            if (_client == null || _serverManager == null)
            {
                return;
            }

            // Also without items: FishNet leaves the player of a client that left to this class (NetSceneSetup).
            _serverManager.OnServerConnectionState += OnServerState;
            _serverManager.OnRemoteConnectionState += OnRemoteState;
            _client.OnClientConnectionState += OnClientState;
            FishNetPlayerCombat.ServerDied += OnDied;
        }

        private void Start()
        {
            if (_content == null || _client == null || _serverManager == null)
            {
                return;
            }

            // In Start: the managers need their NetworkManager.
            _client.RegisterBroadcast<InventoryBroadcast>(OnMessage);
            _clientRegistered = true;
            _serverManager.RegisterBroadcast<InventoryRequestBroadcast>(OnRequest, requireAuthentication: true);
            _serverRegistered = true;
            ClientInventory.Local.Clear();
            ClientInventory.Local.Link = this;
            if (!GameInfo.IsDedicatedServer && !Application.isBatchMode)
            {
                gameObject.AddComponent<GroundViews>().Begin(() => ItemContent.Active, ClientInventory.Local);
            }
        }

        private void OnDisable()
        {
            if (_client == null || _serverManager == null)
            {
                return;
            }

            _client.OnClientConnectionState -= OnClientState;
            _serverManager.OnServerConnectionState -= OnServerState;
            _serverManager.OnRemoteConnectionState -= OnRemoteState;
            FishNetPlayerCombat.ServerDied -= OnDied;
            Forget();
        }

        private void OnDestroy()
        {
            if (_clientRegistered && _client != null)
            {
                _client.UnregisterBroadcast<InventoryBroadcast>(OnMessage);
            }

            if (_serverRegistered && _serverManager != null)
            {
                _serverManager.UnregisterBroadcast<InventoryRequestBroadcast>(OnRequest);
            }

            if (ReferenceEquals(ClientInventory.Local.Link, this))
            {
                ClientInventory.Local.Link = null;
            }

            if (_instance == this)
            {
                _instance = null;
            }
        }

        // ------------------------------------------------------------------ server

        private void Forget()
        {
            if (_server != null && NetServices.Damage != null && ReferenceEquals(NetServices.Damage.Armor, this))
            {
                NetServices.Damage.Armor = null;
            }

            _server?.End();
            _server = null;
        }

        int IArmorSource.ArmorPermille(int entityId, HitboxRegion region) =>
            _server != null && TryFindPlayer(entityId, out var motor) ? _server.ArmorPermille(motor, region) : 0;

        void IArmorSource.OnStopped(int entityId, HitboxRegion region, int centiHp)
        {
            if (_server != null && TryFindPlayer(entityId, out var motor))
            {
                _server.WearArmor(motor, region, centiHp);
            }
        }

        private static bool TryFindPlayer(int entityId, out FishNetPredictedMotor found)
        {
            foreach (var motor in FishNetPredictedMotor.Spawned)
            {
                if (motor.IsSpawned && motor.ObjectId == entityId)
                {
                    found = motor;
                    return true;
                }
            }

            found = null;
            return false;
        }

        private void OnServerState(ServerConnectionStateArgs args)
        {
            if (!_serverManager.IsAnyServerStarted())
            {
                Forget();
                _leaving.Clear();
            }
            else if (_content != null && _server == null && args.ConnectionState == LocalConnectionState.Started)
            {
                _server = InventoryServerFactory.Create();
                if (_server == null)
                {
                    Debug.LogError($"{LogTag} this build has no inventory server; players get the plain starter kit and no loot.");
                    return;
                }

                _server.Begin(_content, _options, Saving());
                _leaveSeconds = LeaveSeconds;
                if (NetServices.Damage != null)
                {
                    NetServices.Damage.Armor = this;
                }

                _left = 0;
                _tickMsSum = _tickMsMax = 0d;
                _tickSamples = 0;
            }
        }

        /// <summary>Null = nothing is saved. The bootstrap has checked the settings before the server started.</summary>
        private SaveOptions Saving()
        {
            var saving = SaveOptions.FromEnvironment(Environment.GetEnvironmentVariable, out var problem);
            if (saving == null || problem != null)
            {
                if (problem != null)
                {
                    Debug.LogError($"{LogTag} NOTHING IS SAVED: {problem}");
                }

                return null;
            }

            saving.ServerId = (NetServices.Launch?.Server.ServerId ?? 1).ToString(CultureInfo.InvariantCulture);
            saving.MapId = MapInfo.Active != null && !string.IsNullOrEmpty(MapInfo.Active.MapId) ? MapInfo.Active.MapId : "greybox";
            saving.Build = GameInfo.Version;
            saving.ContentVersion = RunningWeapons.Version; // not what was asked for: the page takes the numbers named here
            return saving;
        }

        /// <summary>The server ends: who leaves now is gone at once.</summary>
        internal static void StopWaitingForReturns()
        {
            if (_instance != null)
            {
                _instance._leaveSeconds = 0f;
                for (var i = 0; i < _instance._leaving.Count; i++)
                {
                    var leaving = _instance._leaving[i];
                    leaving.Until = 0u;
                    _instance._leaving[i] = leaving;
                }
            }
        }

        private void OnRemoteState(NetworkConnection connection, RemoteConnectionStateArgs args)
        {
            if (args.ConnectionState != RemoteConnectionState.Stopped)
            {
                return;
            }

            // FishNet takes the ownership away right after this, and leaves the object (NetSceneSetup).
            foreach (var motor in FishNetPredictedMotor.Spawned)
            {
                if (motor.IsSpawned && motor.Owner == connection)
                {
                    var dead = motor.IsDeadView || _server == null; // without items there is nothing to loot: gone at once
                    _leaving.Add(new Leaving
                    {
                        Motor = motor, ObjectId = motor.ObjectId,
                        Until = motor.TimeManager.Tick + (dead ? 0u : (uint)(_leaveSeconds * NetworkTimings.ServerTickRate)),
                    });
                    if (!dead)
                    {
                        _left++;
                        Debug.Log($"{LogTag} client {connection.ClientId} left; its player (object {motor.ObjectId}) stays {_leaveSeconds:0} s");
                    }
                }
            }

            _server?.ForgetClient(connection.ClientId);
        }

        private void OnDied(FishNetPlayerCombat victim, DeathEvent death)
        {
            if (_server != null && victim != null && victim.TryGetComponent<FishNetPredictedMotor>(out var motor))
            {
                _server.OnDied(motor);
            }
        }

        private void OnRequest(NetworkConnection connection, InventoryRequestBroadcast message, Channel channel)
        {
            if (_server == null)
            {
                return;
            }

            if (!message.Valid)
            {
                message.Request = new InventoryRequest { Id = message.Request.Id, Kind = (InventoryRequestKind)byte.MaxValue };
            }

            _server.Receive(connection.ClientId, message.Request);
        }

        /// <summary>Called by the session in the post-tick, after the damage of the tick.</summary>
        internal static void ServerTick(uint tick)
        {
            if (_instance != null)
            {
                _instance.RunTick(tick);
            }
        }

        private void RunTick(uint tick)
        {
            var start = Stopwatch.GetTimestamp();
            for (var i = _leaving.Count - 1; i >= 0; i--)
            {
                var leaving = _leaving[i];
                var gone = leaving.Motor == null || !leaving.Motor.IsSpawned || leaving.Motor.ObjectId != leaving.ObjectId;
                // A dead one is removed at once: nobody waits for its respawn.
                if (gone || tick >= leaving.Until || leaving.Motor.IsDeadView)
                {
                    _leaving.RemoveAt(i);
                    if (!gone)
                    {
                        _serverManager.Despawn(leaving.Motor.gameObject);
                    }
                }
            }

            if (_server == null)
            {
                return;
            }

            _server.Tick(tick);
            foreach (var connection in _serverManager.Clients.Values)
            {
                if (!connection.IsActive || !connection.IsAuthenticated || !_server.Compose(connection.ClientId, _message))
                {
                    continue;
                }

                if (connection.IsLocalClient)
                {
                    ClientInventory.Local.Apply(_message);
                }
                else
                {
                    _serverManager.Broadcast(connection, new InventoryBroadcast { Message = _message }, requireAuthenticated: true,
                        Channel.Reliable);
                }
            }

            _server.EndTick();
            var ms = (Stopwatch.GetTimestamp() - start) * 1000d / Stopwatch.Frequency;
            _tickMsSum += ms;
            _tickMsMax = Math.Max(_tickMsMax, ms);
            _tickSamples++;
        }

        /// <summary>The <c>items</c> block of the server stats line.</summary>
        internal static void AppendJson(StringBuilder json)
        {
            if (_instance == null || _instance._server == null)
            {
                return;
            }

            var i = _instance;
            json.Append(",\"items\":{");
            i._server.AppendJson(json);
            json.AppendFormat(CultureInfo.InvariantCulture,
                ",\"left\":{0},\"bytes\":{1},\"messages\":{2},\"changesSent\":{3},\"tickMsMean\":{4:0.000},\"tickMsMax\":{5:0.000}}}",
                i._left, _bytesSent, _messagesSent, FishNetPredictedMotor.ServerLoadoutChanges,
                i._tickSamples > 0 ? i._tickMsSum / i._tickSamples : 0d, i._tickMsMax);
            i._tickMsSum = i._tickMsMax = 0d;
            i._tickSamples = 0;
        }

        // ------------------------------------------------------------------ client

        private void OnClientState(ClientConnectionStateArgs args)
        {
            if (args.ConnectionState == LocalConnectionState.Started)
            {
                Debug.Log($"{LogTag} client: {(_content != null ? _content.Describe() : "no items")}");
            }

            ClientInventory.Local.Clear(); // a new connection knows nothing
        }

        private void OnMessage(InventoryBroadcast broadcast, Channel channel)
        {
            if (broadcast.Message != null)
            {
                ClientInventory.Local.Apply(broadcast.Message);
            }
            else if (!_warnedCorrupt)
            {
                _warnedCorrupt = true;
                Debug.LogError($"{LogTag} an inventory message could not be read; are server and client the same version?");
            }
        }

        void IInventoryLink.Send(in InventoryRequest request)
        {
            if (_client != null && _client.Started)
            {
                _client.Broadcast(new InventoryRequestBroadcast { Request = request, Valid = true }, Channel.Reliable);
            }
        }
    }
}
