using System;

namespace Game.Net
{
    /// <summary>
    /// Starts and stops the local server and/or client. Implemented by the netcode adapter (<c>Game.Net.FishNet</c>);
    /// gameplay, UI and tools use this interface through <see cref="NetServices.Session"/> and never the library.
    /// </summary>
    public interface INetworkSession
    {
        NetRole Role { get; }
        NetConnectionState ServerState { get; }
        NetConnectionState ClientState { get; }

        /// <summary>Why the client last stopped; <see cref="DisconnectReason.None"/> until it has stopped once.</summary>
        DisconnectReason LastDisconnectReason { get; }

        /// <summary>The endpoint of the last <see cref="StartClient"/> call, or null.</summary>
        NetEndpoint? ClientEndpoint { get; }

        /// <summary>Server only: number of connected clients.</summary>
        int ConnectedClientCount { get; }

        event Action<NetConnectionState> ClientStateChanged;
        event Action<NetConnectionState> ServerStateChanged;

        /// <summary>Listens on <see cref="ServerStartOptions.Port"/> (WebSocket) and <see cref="ServerStartOptions.UdpPort"/> (UDP).</summary>
        bool StartServer(ServerStartOptions options);

        bool StartClient(NetEndpoint endpoint);

        /// <summary>Server plus a local client connected to it over WebSocket (editor testing).</summary>
        bool StartHost(ServerStartOptions options);

        void StopClient();
        void StopServer();
    }

    /// <summary>The network tick clock (server-synchronised estimate on clients).</summary>
    public interface INetworkClock
    {
        NetTick Tick { get; }
        int TickRate { get; }
        double TickDelta { get; }
    }

    /// <summary>Connection quality numbers for debug overlays and bot logs.</summary>
    public interface INetStats
    {
        /// <summary>Round-trip time in milliseconds (includes up to one tick of latency), 0 when not connected.</summary>
        long RoundTripMs { get; }

        /// <summary>Client packet loss in percent, or a negative value when the transport cannot measure it (TCP/WebSocket).</summary>
        float PacketLossPercent { get; }

        /// <summary>Short name of the client transport, e.g. "WebSocket" or "UDP".</summary>
        string TransportName { get; }

        /// <summary>Local client's transport payload rates over the last second (zero when not connected).</summary>
        NetTrafficRates ClientTraffic { get; }

        /// <summary>Server's transport payload rates over the last second, all clients together.</summary>
        NetTrafficRates ServerTraffic { get; }

        /// <summary>The local player's reconcile corrections since the client connected.</summary>
        PredictionErrorStats Prediction { get; }
    }
}
