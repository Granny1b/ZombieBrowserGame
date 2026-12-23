#if UNITY_SERVER || UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Globalization;
using System.Net;
using FishNet.Managing.Client;
using FishNet.Managing.Timing;
using FishNet.Serializing;
using FishNet.Transporting;
using UnityEngine;

namespace Game.Net.FishNet
{
    /// <summary>
    /// A test client that floods the server, to see the guard cut it off (ADR 036): <c>-bot -botFlood N</c> sends N messages a
    /// second on top of a normal bot's, <c>-botFlood N,B</c> messages of B bytes. It starts five seconds after it was let in, and
    /// only against a server on this machine. Not in the clients that players get.
    /// </summary>
    internal sealed class FloodBot : MonoBehaviour
    {
        private const double WaitSeconds = 5d;
        private const int MostBytes = 1000; // FishNet itself throws out whoever sends more than 1022 in one message

        private ClientManager _client;
        private TimeManager _time;
        private FishNetCountingMultipass _multipass;
        private int _perSecond;
        private byte[] _padding;
        private double _startAt = -1d;
        private double _owed;
        private long _sent;

        /// <summary>False = this is no such bot.</summary>
        internal static bool TryParse(string[] args, out int perSecond, out int bytes)
        {
            perSecond = 0;
            bytes = 0;
            var i = Array.LastIndexOf(args, "-botFlood");
            if (Array.IndexOf(args, "-bot") < 0 || i < 0 || i + 1 >= args.Length)
            {
                return false;
            }

            var parts = args[i + 1].Split(',');
            return int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out perSecond) && perSecond > 0 &&
                   (parts.Length == 1 || int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out bytes) && bytes <= MostBytes);
        }

        internal static void InstallIfAsked(GameObject manager)
        {
            if (TryParse(Environment.GetCommandLineArgs(), out var perSecond, out var bytes))
            {
                var bot = manager.AddComponent<FloodBot>();
                bot._perSecond = perSecond;
                bot._padding = new byte[Math.Max(1, bytes - 12)]; // 12: what is written around it
            }
        }

        private void Awake()
        {
            _client = GetComponent<ClientManager>();
            _time = GetComponent<TimeManager>();
            _multipass = GetComponent<FishNetCountingMultipass>();
        }

        private void Update()
        {
            if (!_client.Started || !_client.Connection.IsAuthenticated || !IsLocal(NetServices.Session?.ClientEndpoint))
            {
                _startAt = -1d;
                return;
            }

            var now = Time.realtimeSinceStartupAsDouble;
            if (_startAt < 0d)
            {
                _startAt = now + WaitSeconds;
                _owed = 0d;
                Debug.Log($"[FloodBot] {_perSecond} messages a second in {WaitSeconds:0} s ({_sent} sent before)");
            }

            if (now < _startAt)
            {
                return;
            }

            // A message FishNet can read and that nobody listens to.
            var writer = WriterPool.Retrieve();
            writer.WriteTickUnpacked(_time.Tick);
            writer.WriteUInt16Unpacked((ushort)PacketId.Broadcast);
            writer.WriteUInt16Unpacked(0);
            writer.WriteUInt8ArrayAndSize(_padding);
            for (_owed += Time.unscaledDeltaTime * _perSecond; _owed >= 1d; _owed--)
            {
                _multipass.SendToServer((byte)Channel.Reliable, writer.GetArraySegment());
                _sent++;
            }

            writer.Store();
        }

        private static bool IsLocal(NetEndpoint? server) =>
            server.HasValue && (server.Value.Host == "localhost" || IPAddress.TryParse(server.Value.Host, out var ip) && IPAddress.IsLoopback(ip));
    }
}
#endif
