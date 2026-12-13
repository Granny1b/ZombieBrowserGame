using System;
using System.Collections.Generic;
using FishNet.Managing;
using FishNet.Transporting;
using FishNet.Transporting.Multipass;

namespace Game.Net.FishNet
{
    /// <summary>
    /// <see cref="Multipass"/> that counts the payload bytes and messages it hands to / gets from its transports,
    /// in total and per client. FishNet's own traffic statistics are off in release/server builds and their numbers
    /// are internal, so the server stats line and the net overlay read these counters instead. Counts are transport
    /// payloads (FishNet bundles), without WebSocket/TCP/UDP headers.
    /// </summary>
    public sealed class FishNetCountingMultipass : Multipass
    {
        private readonly Dictionary<int, TrafficTotals> _perClient = new Dictionary<int, TrafficTotals>();
        private TrafficTotals _client;
        private TrafficTotals _server;
        private bool _subscribed;

        /// <summary>This process as a client: sent to and received from the server.</summary>
        public TrafficTotals ClientTotals => _client;

        /// <summary>This process as a server: all clients together.</summary>
        public TrafficTotals ServerTotals => _server;

        /// <summary>Per connected client id (removed when the client disconnects).</summary>
        public IReadOnlyDictionary<int, TrafficTotals> PerClientTotals => _perClient;

        /// <summary>Raised after each server-side outgoing iteration (the end of a server tick's network work).</summary>
        public event Action ServerOutgoingIterated;

        public override void Initialize(NetworkManager networkManager, int transportIndex)
        {
            base.Initialize(networkManager, transportIndex);
            if (_subscribed)
            {
                return;
            }

            // Our own events, after Multipass has mapped transport connection ids to client ids.
            OnClientReceivedData += CountClientReceived;
            OnServerReceivedData += CountServerReceived;
            OnRemoteConnectionState += ForgetDisconnectedClient;
            _subscribed = true;
        }

        // No OnDestroy here: Unity would call it instead of Multipass's private one (which shuts the transports
        // down). The handlers above live and die with this component, so there is nothing to unsubscribe.

        public override void SendToServer(byte channelId, ArraySegment<byte> segment)
        {
            _client.AddOut(segment.Count);
            base.SendToServer(channelId, segment);
        }

        public override void SendToClient(byte channelId, ArraySegment<byte> segment, int connectionId)
        {
            _server.AddOut(segment.Count);
            _perClient.TryGetValue(connectionId, out var totals);
            totals.AddOut(segment.Count);
            _perClient[connectionId] = totals;
            base.SendToClient(channelId, segment, connectionId);
        }

        public override void IterateOutgoing(bool asServer)
        {
            base.IterateOutgoing(asServer);
            if (asServer)
            {
                ServerOutgoingIterated?.Invoke();
            }
        }

        private void CountClientReceived(ClientReceivedDataArgs args) => _client.AddIn(args.Data.Count);

        private void CountServerReceived(ServerReceivedDataArgs args)
        {
            _server.AddIn(args.Data.Count);
            _perClient.TryGetValue(args.ConnectionId, out var totals);
            totals.AddIn(args.Data.Count);
            _perClient[args.ConnectionId] = totals;
        }

        private void ForgetDisconnectedClient(RemoteConnectionStateArgs args)
        {
            if (args.ConnectionState == RemoteConnectionState.Stopped)
            {
                _perClient.Remove(args.ConnectionId);
            }
        }
    }
}
