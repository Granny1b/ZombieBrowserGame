using System;

namespace Game.Net
{
    /// <summary>What this process currently runs as. A bot is a <see cref="Client"/> (see <see cref="LaunchMode.Bot"/>).</summary>
    public enum NetRole : byte
    {
        None = 0,
        Server = 1,
        Client = 2,
        Host = 3, // server and client in one process (editor testing)
    }

    /// <summary>State of the local client or server connection, independent of the netcode library.</summary>
    public enum NetConnectionState : byte
    {
        Stopped = 0,
        Starting = 1,
        Started = 2,
        Stopping = 3,
    }

    /// <summary>Why the local client connection last stopped.</summary>
    public enum DisconnectReason : byte
    {
        None = 0,

        /// <summary>We called stop ourselves (panel button, shutdown).</summary>
        LocalStop = 1,

        /// <summary>The connection never reached <see cref="NetConnectionState.Started"/> (server down, wrong URL).</summary>
        ConnectFailed = 2,

        /// <summary>We were connected and lost the connection (server stopped, kicked, network, timeout).</summary>
        ConnectionLost = 3,
    }

    /// <summary>A server simulation tick. Ticks run at <see cref="NetworkTimings.ServerTickRate"/> per second.</summary>
    public readonly struct NetTick : IEquatable<NetTick>, IComparable<NetTick>
    {
        public readonly uint Value;

        public NetTick(uint value) => Value = value;

        public bool Equals(NetTick other) => Value == other.Value;
        public override bool Equals(object obj) => obj is NetTick other && Equals(other);
        public override int GetHashCode() => (int)Value;
        public int CompareTo(NetTick other) => Value.CompareTo(other.Value);
        public override string ToString() => Value.ToString();

        public static bool operator ==(NetTick a, NetTick b) => a.Value == b.Value;
        public static bool operator !=(NetTick a, NetTick b) => a.Value != b.Value;
    }
}
