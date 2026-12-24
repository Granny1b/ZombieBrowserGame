using System;
using System.Collections.Generic;
using FishNet.Authenticating;
using FishNet.Broadcast;
using FishNet.CodeGenerating;
using FishNet.Connection;
using FishNet.Managing.Client;
using FishNet.Managing.Server;
using FishNet.Serializing;
using FishNet.Transporting;
using Game.Core;
using Game.Inventory;
using UnityEngine;

namespace Game.Net.FishNet
{
    /// <summary>Client -> server, the first thing it says (ADR 011 S4). Only <see cref="Protocol"/> is set when that differs.</summary>
    [UseGlobalCustomSerializer]
    public struct JoinBroadcast : IBroadcast
    {
        public byte Protocol;
        public uint Content;
        public ulong Page;
        public bool IsAutomatic;

        /// <summary>Empty = none. Never log it.</summary>
        public string Ticket;
    }

    /// <summary>Server -> client, right before it closes the connection.</summary>
    public struct JoinRefusedBroadcast : IBroadcast
    {
        public byte Reason;
    }

    internal static class JoinSerializers
    {
        public static void WriteJoinBroadcast(this Writer writer, JoinBroadcast value)
        {
            writer.WriteUInt8Unpacked(value.Protocol); // first, for all time
            writer.WriteUInt32Unpacked(value.Content);
            writer.WriteUInt64Unpacked(value.Page);
            writer.WriteBoolean(value.IsAutomatic);
            writer.WriteString(value.Ticket ?? string.Empty);
        }

        public static JoinBroadcast ReadJoinBroadcast(this Reader reader)
        {
            var value = new JoinBroadcast { Protocol = reader.ReadUInt8Unpacked(), Ticket = string.Empty };
            if (value.Protocol == FishNetJoin.Protocol)
            {
                value.Content = reader.ReadUInt32Unpacked();
                value.Page = reader.ReadUInt64Unpacked();
                value.IsAutomatic = reader.ReadBoolean();
                value.Ticket = reader.ReadStringAllocated();
            }
            else
            {
                reader.Skip(reader.Remaining); // unknown bytes; this client goes anyway
            }

            return value;
        }
    }

    /// <summary>
    /// Lets clients in (ADR 011 S4). A client is authenticated once it showed that it runs the same build and, on a server that
    /// saves, a ticket for its character. Adds itself to the NetworkManager like <see cref="FishNetInventory"/>. It also ends
    /// the server in good order: when the process is told to stop, when an admin lets it start again, and when saving has failed.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class FishNetJoin : Authenticator
    {
        /// <summary>Raise it when messages change in a way that old clients cannot read.</summary>
        public const byte Protocol = 1;

        /// <summary>For the whole join. Shorter than the 20 s after which a silent WebSocket is closed without a word.</summary>
        private const float AnswerSeconds = 10f;

        /// <summary>Tickets are redeemed one at a time, so one address may not fill the line; it is told to try again.</summary>
        private const int WaitingPerAddress = 8;

        private const float GoodbyeSeconds = 1f; // until everybody has read why
        private const float StopSeconds = 8f; // the container gets 15
        private const string LogTag = "[Join]";

        private sealed class Waiting
        {
            public NetworkConnection Connection;
            public float Until;
            public bool HasAsked;
            public string Address;
        }

        private readonly Dictionary<int, Waiting> _waiting = new Dictionary<int, Waiting>();
        private readonly List<int> _late = new List<int>();
        private ServerManager _server;
        private ClientManager _client;
        private bool _registered;
        private bool _isFailing;
        private bool _isStopping;
        private bool _mayQuit;
        private float _endAt;
        private float _quitAt;
        private readonly ServerRestart _restart = new ServerRestart();
        private float _startedAt = -1f;
        private JoinRefusal _goodbye = JoinRefusal.NotReady; // what everybody hears when the server stops

        public override event Action<NetworkConnection, bool> OnAuthenticationResult;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            var session = FindFirstObjectByType<FishNetSession>();
            if (session != null && session.GetComponent<FishNetJoin>() == null)
            {
                session.gameObject.AddComponent<FishNetJoin>();
            }
        }

        private void Awake()
        {
            _server = GetComponent<ServerManager>();
            _client = GetComponent<ClientManager>();
            _server.SetAuthenticator(this);
        }

        private void OnEnable()
        {
            _server.OnRemoteConnectionState += OnRemoteState;
            _server.OnServerConnectionState += OnServerState;
            _client.OnClientConnectionState += OnClientState;
            _client.OnAuthenticated += OnAccepted;
            Application.wantsToQuit += OnWantsToQuit;
        }

        private void Start()
        {
            SharedContent.Set("map", MapInfo.Active != null ? MapInfo.Active.ComputeHash() : 0u);
            _server.RegisterBroadcast<JoinBroadcast>(OnJoin, requireAuthentication: false);
            _client.RegisterBroadcast<JoinRefusedBroadcast>(OnRefused);
            _registered = true;
        }

        private void OnDisable()
        {
            _server.OnRemoteConnectionState -= OnRemoteState;
            _server.OnServerConnectionState -= OnServerState;
            _client.OnClientConnectionState -= OnClientState;
            _client.OnAuthenticated -= OnAccepted;
            Application.wantsToQuit -= OnWantsToQuit;
        }

        private void OnDestroy()
        {
            if (_registered && _server != null && _client != null)
            {
                _server.UnregisterBroadcast<JoinBroadcast>(OnJoin);
                _client.UnregisterBroadcast<JoinRefusedBroadcast>(OnRefused);
            }
        }

        // ------------------------------------------------------------------ client

        private void OnClientState(ClientConnectionStateArgs args)
        {
            if (args.ConnectionState != LocalConnectionState.Started)
            {
                return;
            }

            var join = NetServices.Join;
            Debug.Log($"{LogTag} client content {SharedContent.Describe()}");
            _client.Broadcast(new JoinBroadcast
            {
                Protocol = Protocol, Content = SharedContent.Hash, Page = join?.Page ?? 0ul, IsAutomatic = join?.IsAutomatic ?? false,
                Ticket = join?.Ticket ?? string.Empty,
            }, Channel.Reliable);
        }

        private void OnAccepted() => NetServices.Join?.OnAccepted();

        private void OnRefused(JoinRefusedBroadcast message, Channel channel)
        {
            var why = (JoinRefusal)message.Reason;
            Debug.Log($"{LogTag} the server says: {why}");
            NetServices.Join?.OnRefused(why);
        }

        // ------------------------------------------------------------------ server

        private static IInventoryServer Items => FishNetInventory.Server;

        private void OnServerState(ServerConnectionStateArgs args)
        {
            if (!_server.IsAnyServerStarted())
            {
                _waiting.Clear();
                _isFailing = false;
                _startedAt = -1f;
                _restart.Stop();
                PlayerServices.Directory.Clear();
            }
            else if (_startedAt < 0f && args.ConnectionState == LocalConnectionState.Started)
            {
                _startedAt = Time.unscaledTime;
            }
        }

        public override void OnRemoteConnection(NetworkConnection connection) =>
            _waiting[connection.ClientId] = new Waiting { Connection = connection, Until = Time.unscaledTime + AnswerSeconds };

        private void OnRemoteState(NetworkConnection connection, RemoteConnectionStateArgs args)
        {
            if (args.ConnectionState == RemoteConnectionState.Stopped)
            {
                _waiting.Remove(connection.ClientId); // FishNetInventory tells the item server
                PlayerServices.Directory.ClientLeft(connection.ClientId);
            }
        }

        private void OnJoin(NetworkConnection connection, JoinBroadcast message, Channel channel)
        {
            var id = connection.ClientId;
            if (!_waiting.TryGetValue(id, out var waiting) || waiting.HasAsked)
            {
                return; // once per connection
            }

            waiting.HasAsked = true;
            if (message.Protocol != Protocol || message.Content != SharedContent.Hash)
            {
                Debug.Log($"{LogTag} client {id} runs another build (protocol {message.Protocol}, content " +
                          $"{StableHash.Format(message.Content)}); this server: {Protocol}, {SharedContent.Describe()}");
                Finish(waiting, id, JoinRefusal.OtherVersion);
            }
            else if (_isStopping || _isFailing)
            {
                Finish(waiting, id, _goodbye);
            }
            else if (Items == null)
            {
                Finish(waiting, id, JoinRefusal.None);
            }
            else if (Items.Saving != SaveStatus.Off && IsCrowded(waiting))
            {
                Finish(waiting, id, JoinRefusal.NotReady);
            }
            else
            {
                Items.SendAway = SendAway;
                Items.Join(id, message.Ticket, message.Page, message.IsAutomatic, why => Finish(waiting, id, why));
            }
        }

        private bool IsCrowded(Waiting waiting)
        {
            waiting.Address = waiting.Connection.GetAddress();
            var others = 0;
            foreach (var other in _waiting.Values)
            {
                others += other != waiting && other.HasAsked && other.Address == waiting.Address ? 1 : 0;
            }

            return others >= WaitingPerAddress;
        }

        private void Finish(Waiting waiting, int clientId, JoinRefusal why)
        {
            if (!_waiting.TryGetValue(clientId, out var now) || now != waiting)
            {
                return; // gone, and perhaps somebody else has its number by now
            }

            _waiting.Remove(clientId);
            var connection = waiting.Connection;
            if (!connection.IsActive)
            {
                return;
            }

            if (why == JoinRefusal.None)
            {
                var who = IdentityOf(clientId);
                why = PlayerServices.JoinGate?.Invoke(clientId, who) ?? JoinRefusal.None;
                if (why == JoinRefusal.None)
                {
                    PlayerServices.Directory.Join(clientId, who); // before anything else can ask who it is
                    OnAuthenticationResult?.Invoke(connection, true);
                    return;
                }

                Items?.ForgetClient(clientId); // its character was loaded already
            }

            Tell(connection, why);
            OnAuthenticationResult?.Invoke(connection, false); // sends what waits, then closes
        }

        private static readonly Guid DevParty = new Guid("d0d0d0d0-0000-4000-8000-000000000001");

        private static PlayerIdentity IdentityOf(int clientId)
        {
            if (Items != null && Items.TryGetIdentity(clientId, out var who))
            {
                return who;
            }

            // Nothing is saved: somebody new every time. Only here do the dev options count, never on a server that saves.
            var standing = new PlayerStanding();
            if (Items == null || Items.Saving == SaveStatus.Off)
            {
                var launch = NetServices.Launch;
                standing.Role = Application.isEditor || launch != null && launch.DevAdmin ? PlayerRole.Admin : PlayerRole.Player;
                standing.Party = launch != null && launch.DevParty ? DevParty : Guid.Empty;
            }

            return new PlayerIdentity(Guid.NewGuid(), Guid.NewGuid(), $"Player {clientId}", standing);
        }

        private void Tell(NetworkConnection connection, JoinRefusal why) =>
            _server.Broadcast(connection, new JoinRefusedBroadcast { Reason = (byte)why }, requireAuthenticated: false, Channel.Reliable);

        private void SendAway(int clientId, JoinRefusal why)
        {
            if (_server.Clients.TryGetValue(clientId, out var connection) && connection.IsActive)
            {
                _waiting.Remove(clientId);
                Tell(connection, why);
                connection.Disconnect(false);
            }
        }

        private void SendAllAway()
        {
            foreach (var clientId in new List<int>(_server.Clients.Keys))
            {
                SendAway(clientId, _goodbye);
            }
        }

        private void Update()
        {
            var now = Time.unscaledTime;
            foreach (var pair in _waiting)
            {
                if (now >= pair.Value.Until)
                {
                    _late.Add(pair.Key);
                }
            }

            foreach (var id in _late)
            {
                Debug.Log($"{LogTag} client {id}: {(_waiting[id].HasAsked ? "the answer takes too long" : "never asked to join")}");
                Items?.ForgetClient(id); // an answer that still comes only opens the session, which then ends
                Finish(_waiting[id], id, JoinRefusal.NotReady);
            }

            _late.Clear();
            if (_mayQuit)
            {
                return;
            }

            if (_isStopping)
            {
                RunStop(now);
            }
            else if (Items != null && Items.Saving == SaveStatus.Failed)
            {
                _restart.Stop();
                RunFailure(now);
            }
            else if (_restart.Tick(now, Items != null && Items.Saving == SaveStatus.Ready))
            {
                Debug.Log($"{LogTag} the countdown is over: the server ends and its container starts it again");
                _goodbye = JoinRefusal.Restarting;
                Application.Quit(0); // the same good end as on SIGTERM: OnWantsToQuit
            }
        }

        // ------------------------------------------------------------------ an admin lets it start again (ADR 045)

        /// <summary>What <see cref="TryRestart"/> would say now: ask before doing what only makes sense with a restart.</summary>
        public RestartAnswer MayRestart() => _restart.Ask(FactsAt(Time.unscaledTime));

        /// <summary>Server: in so many seconds (<see cref="ServerRestart.IsChoice"/>) it ends, and its container starts it again.</summary>
        public RestartAnswer TryRestart(float seconds)
        {
            var now = Time.unscaledTime;
            return _restart.TryStart(now, seconds, FactsAt(now));
        }

        /// <summary>False = there was no countdown.</summary>
        public bool StopRestart() => _restart.Stop();

        /// <summary>For the line that everybody sees. False = no restart is planned.</summary>
        public bool TryGetRestart(out float secondsLeft) => _restart.TryGetSecondsLeft(Time.unscaledTime, out secondsLeft);

        private RestartFacts FactsAt(float now)
        {
            var saving = Items != null ? Items.Saving : SaveStatus.Off;
            return new RestartFacts
            {
                IsSavingServer = GameInfo.IsDedicatedServer && saving != SaveStatus.Off,
                IsEnding = _isStopping || _isFailing || _mayQuit || saving == SaveStatus.Failed,
                CanSave = saving == SaveStatus.Ready, SecondsUp = _startedAt < 0f ? 0f : now - _startedAt,
            };
        }

        // ------------------------------------------------------------------ the end of a server that saves

        /// <summary>What happens from here on is not saved, so nobody may go on playing.</summary>
        private void RunFailure(float now)
        {
            if (!_isFailing)
            {
                _isFailing = true;
                _endAt = now + GoodbyeSeconds;
                Debug.LogError($"{LogTag} saving has failed: everybody is sent away and this server ends");
                SendAllAway();
            }
            else if (now >= _endAt)
            {
                _server.StopConnection(true);
                if (GameInfo.IsDedicatedServer)
                {
                    _mayQuit = true;
                    Application.Quit(1); // the container starts it again
                }
            }
        }

        /// <summary>SIGTERM, for example a deploy: everybody leaves at once and everything is stored first.</summary>
        private bool OnWantsToQuit()
        {
            if (_isStopping)
            {
                return _mayQuit;
            }

            if (_mayQuit || Items == null || Items.Saving == SaveStatus.Off || !GameInfo.IsDedicatedServer)
            {
                return true;
            }

            var now = Time.unscaledTime;
            (_isStopping, _endAt, _quitAt) = (true, now + StopSeconds, now + 0.5f);
            _restart.Stop(); // a countdown that this end was quicker than
            Debug.Log($"{LogTag} the server stops: everybody is sent away, then the rest is stored");
            FishNetInventory.StopWaitingForReturns();
            SendAllAway();
            return false;
        }

        private void RunStop(float now)
        {
            var stored = Items == null || Items.Stop();
            if (now >= _quitAt && stored || now >= _endAt)
            {
                Debug.Log($"{LogTag} {(stored ? "everything is stored" : "NOT everything could be stored")}; the server ends");
                _mayQuit = true;
                Application.Quit(stored ? 0 : 1);
            }
        }
    }
}
