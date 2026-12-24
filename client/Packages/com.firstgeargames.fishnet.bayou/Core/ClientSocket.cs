using JamesFrowen.SimpleWeb;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace FishNet.Transporting.Bayou.Client
{
    public class ClientSocket : CommonSocket
    {
        ~ClientSocket()
        {
            StopConnection();
        }

        #region Private.
        #region Configuration.
        /// <summary>
        /// Address to bind server to.
        /// </summary>
        private string _address = string.Empty;
        /// <summary>
        /// Port used by server.
        /// </summary>
        private ushort _port;
        /// <summary>
        /// ZGZ patch (a): request path (and optional query) used when connecting, e.g. "/play/1".
        /// </summary>
        private string _path = string.Empty;
        /// <summary>
        /// MTU sizes for each channel.
        /// </summary>
        private int _mtu;
        #endregion
        #region Queues.
        /// <summary>
        /// Outbound messages which need to be handled.
        /// </summary>
        private Queue<Packet> _outgoing = new Queue<Packet>();
        #endregion
        /// <summary>
        /// Client socket manager.
        /// </summary>
        private SimpleWebClient _client;
        #endregion

        /// <summary>
        /// Initializes this for use.
        /// </summary>
        /// <param name="t"></param>
        internal void Initialize(Transport t, int mtu)
        {
            base.Transport = t;
            _mtu = mtu;
        }

        /// <summary>
        /// Threaded operation to process client actions.
        /// </summary>
        private void Socket(bool useWss)
        {

            // ZGZ patch (f): noDelay on. Each bundle is one write, and with Nagle the second of a tick waited for the first's ACK.
            TcpConfig tcpConfig = new TcpConfig(true, 5000, 20000);
            _client = SimpleWebClient.Create(ushort.MaxValue, 5000, tcpConfig);

            _client.onConnect += _client_onConnect;
            _client.onDisconnect += _client_onDisconnect;
            _client.onData += _client_onData;
            _client.onError += _client_onError;

            Uri uri = BuildUri(useWss, _address, _port, _path);
            base.SetConnectionState(LocalConnectionState.Starting, false);
            _client.Connect(uri);
        }

        /// <summary>
        /// ZGZ patch (a): builds the URI the client connects to.
        /// <para>path may be null or empty (connects to "/"), with or without a leading '/', and may carry a query after '?'.</para>
        /// </summary>
        /// <param name="useWss">True for wss, false for ws.</param>
        /// <param name="address">Host name or IP address only, without scheme, port or path.</param>
        /// <param name="port">Port to connect to.</param>
        /// <param name="path">Request path, for example "/play/1".</param>
        public static Uri BuildUri(bool useWss, string address, ushort port, string path)
        {
            UriBuilder builder = new UriBuilder
            {
                Scheme = (useWss) ? "wss" : "ws",
                Host = address,
                Port = port
            };

            if (!string.IsNullOrWhiteSpace(path))
            {
                path = path.Trim();
                string query = null;
                int queryStart = path.IndexOf('?');
                if (queryStart >= 0)
                {
                    query = path.Substring(queryStart + 1);
                    path = path.Substring(0, queryStart);
                }

                if (path.Length > 0 && path[0] != '/')
                    path = "/" + path;
                if (path.Length > 0)
                    builder.Path = path;
                if (!string.IsNullOrEmpty(query))
                    builder.Query = query;
            }

            return builder.Uri;
        }

        private void _client_onError(Exception obj)
        {
            StopConnection();
        }

        private void _client_onData(ArraySegment<byte> data)
        {
            // ZGZ patch (e): our own state, not the socket's. That one is closed already when the last messages and the close
            // arrive within one frame (a hidden tab), and they would be lost. The queue is in order, so ours is still Started.
            if (_client == null || base.GetConnectionState() != LocalConnectionState.Started)
                return;

            Channel channel;
            data = base.RemoveChannel(data, out channel);
            ClientReceivedDataArgs dataArgs = new ClientReceivedDataArgs(data, channel, base.Transport.Index);
            base.Transport.HandleClientReceivedDataArgs(dataArgs);
        }

        private void _client_onDisconnect()
        {
            StopConnection();
        }

        private void _client_onConnect()
        {
            base.SetConnectionState(LocalConnectionState.Started, false);
        }


        /// <summary>
        /// Starts the client connection.
        /// </summary>
        /// <param name="address"></param>
        /// <param name="port"></param>
        /// <param name="useWss"></param>
        /// <param name="path">ZGZ patch (a): request path, for example "/play/1". Null or empty for "/".</param>
        internal bool StartConnection(string address, ushort port, bool useWss, string path)
        {
            if (base.GetConnectionState() != LocalConnectionState.Stopped)
                return false;

            base.SetConnectionState(LocalConnectionState.Starting, false);
            //Assign properties.
            _port = port;
            _address = address;
            _path = path;

            ResetQueues();
            Socket(useWss);

            return true;
        }


        /// <summary>
        /// Stops the local socket.
        /// </summary>
        internal bool StopConnection()
        {
            if (base.GetConnectionState() == LocalConnectionState.Stopped || base.GetConnectionState() == LocalConnectionState.Stopping)
                return false;

            base.SetConnectionState(LocalConnectionState.Stopping, false);
            _client.Disconnect();
            base.SetConnectionState(LocalConnectionState.Stopped, false);
            return true;
        }

        /// <summary>
        /// Resets queues.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void ResetQueues()
        {
            base.ClearPacketQueue(ref _outgoing);
        }


        /// <summary>
        /// Dequeues and processes outgoing.
        /// </summary>
        private void DequeueOutgoing()
        {
            int count = _outgoing.Count;
            for (int i = 0; i < count; i++)
            {
                Packet outgoing = _outgoing.Dequeue();
                base.AddChannel(ref outgoing);
                _client.Send(outgoing.GetArraySegment());
                outgoing.Dispose();
            }
        }

        /// <summary>
        /// Allows for Outgoing queue to be iterated.
        /// </summary>
        internal void IterateOutgoing()
        {
            DequeueOutgoing();
        }

        /// <summary>
        /// Iterates the Incoming queue.
        /// </summary>
        internal void IterateIncoming()
        {
            if (_client == null)
                return;

            /* This has to be called even if not connected because it will also poll events such as
             * Connected, or Disconnected, ect. */
            _client.ProcessMessageQueue();
        }

        /// <summary>
        /// Sends a packet to the server.
        /// </summary>
        internal void SendToServer(byte channelId, ArraySegment<byte> segment)
        {
            //Not started, cannot send.
            if (base.GetConnectionState() != LocalConnectionState.Started)
                return;

            base.Send(ref _outgoing, channelId, segment, -1);
        }


    }
}
