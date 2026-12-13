using System;

namespace Game.Net
{
    public enum NetTransportKind : byte
    {
        /// <summary>ws:// or wss:// (Bayou). The only transport browsers can use.</summary>
        WebSocket = 0,

        /// <summary>udp:// (Tugboat). Desktop and bots only.</summary>
        Udp = 1,
    }

    /// <summary>
    /// Where a client connects: transport, host, port and (WebSocket only) the request path. The path lets the
    /// reverse proxy route <c>/play/&lt;serverId&gt;</c> to the right game server; the game server ignores it.
    /// </summary>
    public readonly struct NetEndpoint : IEquatable<NetEndpoint>
    {
        public readonly NetTransportKind Transport;
        public readonly bool Secure;
        public readonly string Host;
        public readonly ushort Port;
        public readonly string Path;

        public NetEndpoint(NetTransportKind transport, bool secure, string host, ushort port, string path)
        {
            Transport = transport;
            Secure = secure && transport == NetTransportKind.WebSocket;
            Host = host ?? string.Empty;
            Port = port;
            Path = transport == NetTransportKind.WebSocket ? NormalizePath(path) : string.Empty;
        }

        /// <summary>The proxy route of a game server, e.g. "/play/1".</summary>
        public static string PlayPath(int serverId) => "/play/" + serverId;

        public string Url => Transport == NetTransportKind.Udp
            ? $"udp://{FormatHost(Host)}:{Port}"
            : $"{(Secure ? "wss" : "ws")}://{FormatHost(Host)}:{Port}{Path}";

        public override string ToString() => Url;

        /// <summary>
        /// Parses a connect address. Accepts <c>ws://</c>, <c>wss://</c>, <c>http://</c> (= ws), <c>https://</c> (= wss)
        /// and <c>udp://</c>. A bare "host" or "host:port" means a direct WebSocket connection to the game server
        /// (default port <see cref="ServerStartOptions.DefaultPort"/>). Scheme URLs without a port use 80/443
        /// (that is what a proxy listens on) and <see cref="ServerStartOptions.DefaultUdpPort"/> for udp.
        /// </summary>
        public static bool TryParse(string address, out NetEndpoint endpoint, out string error)
        {
            endpoint = default;
            error = null;
            var text = address?.Trim();
            if (string.IsNullOrEmpty(text))
            {
                error = "address is empty";
                return false;
            }

            var bare = text.IndexOf("://", StringComparison.Ordinal) < 0;
            if (bare)
            {
                text = "ws://" + text;
            }

            if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host))
            {
                error = $"'{address}' is not a valid address";
                return false;
            }

            NetTransportKind transport;
            bool secure;
            int defaultPort;
            switch (uri.Scheme.ToLowerInvariant())
            {
                case "ws":
                case "http":
                    transport = NetTransportKind.WebSocket;
                    secure = false;
                    defaultPort = bare ? ServerStartOptions.DefaultPort : 80;
                    break;
                case "wss":
                case "https":
                    transport = NetTransportKind.WebSocket;
                    secure = true;
                    defaultPort = 443;
                    break;
                case "udp":
                    transport = NetTransportKind.Udp;
                    secure = false;
                    defaultPort = ServerStartOptions.DefaultUdpPort;
                    break;
                default:
                    error = $"unsupported scheme '{uri.Scheme}' (use ws, wss or udp)";
                    return false;
            }

            // Uri reports -1 (or the scheme default) when the URL has no port; ws/wss defaults differ per runtime.
            var port = HasExplicitPort(text, uri) ? uri.Port : defaultPort;
            if (port <= 0 || port > ushort.MaxValue)
            {
                error = $"invalid port in '{address}'";
                return false;
            }

            endpoint = new NetEndpoint(transport, secure, uri.Host.Trim('[', ']'), (ushort)port, uri.PathAndQuery);
            return true;
        }

        /// <summary>
        /// WebGL: the game server endpoint for the page the client was loaded from, through the same proxy.
        /// <c>https://host[:port]/...</c> → <c>wss://host[:port]/play/&lt;id&gt;</c>, <c>http://</c> → <c>ws://</c>.
        /// </summary>
        public static bool TryFromPageUrl(string pageUrl, int serverId, out NetEndpoint endpoint)
        {
            endpoint = default;
            if (string.IsNullOrWhiteSpace(pageUrl) || !Uri.TryCreate(pageUrl.Trim(), UriKind.Absolute, out var page))
            {
                return false;
            }

            bool secure;
            switch (page.Scheme.ToLowerInvariant())
            {
                case "https":
                    secure = true;
                    break;
                case "http":
                    secure = false;
                    break;
                default:
                    return false; // file://, blob:, ... : no server to derive
            }

            var port = page.Port > 0 ? page.Port : (secure ? 443 : 80);
            endpoint = new NetEndpoint(NetTransportKind.WebSocket, secure, page.Host.Trim('[', ']'), (ushort)port,
                PlayPath(serverId));
            return true;
        }

        public bool Equals(NetEndpoint other) =>
            Transport == other.Transport && Secure == other.Secure && Port == other.Port &&
            string.Equals(Host, other.Host, StringComparison.OrdinalIgnoreCase) && Path == other.Path;

        public override bool Equals(object obj) => obj is NetEndpoint other && Equals(other);

        public override int GetHashCode() => (Url ?? string.Empty).GetHashCode();

        private static string NormalizePath(string path)
        {
            path = path?.Trim();
            if (string.IsNullOrEmpty(path))
            {
                return "/";
            }

            return path[0] == '/' ? path : "/" + path;
        }

        private static string FormatHost(string host) => host.IndexOf(':') >= 0 ? $"[{host}]" : host;

        private static bool HasExplicitPort(string text, Uri uri)
        {
            // The authority is between "://" and the next '/', '?' or '#'. A port follows the last ':' after any ']' (IPv6).
            var start = text.IndexOf("://", StringComparison.Ordinal) + 3;
            var end = text.IndexOfAny(new[] { '/', '?', '#' }, start);
            var authority = end < 0 ? text.Substring(start) : text.Substring(start, end - start);
            var colon = authority.LastIndexOf(':');
            return colon > authority.LastIndexOf(']') && colon < authority.Length - 1 && uri.Port > 0;
        }
    }
}
