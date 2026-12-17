using System.Net;
using System.Net.Sockets;

namespace Game.Api.Http;

/// <summary>Where a request came from, for rate limits only (ADR 010 P2).</summary>
internal static class ClientAddress
{
    /// <summary>
    /// The client's address as a limiter key. Behind our proxy that is the last X-Forwarded-For entry, which Caddy writes
    /// itself; it is only believed when the connection comes from a private network. An IPv6 client gets one key per /64,
    /// because it can use every address in there.
    /// </summary>
    public static string KeyOf(HttpContext http)
    {
        var address = Normalize(http.Connection.RemoteIpAddress);
        if (address is null || IsPrivate(address))
        {
            var forwarded = http.Request.Headers["X-Forwarded-For"].ToString();
            var last = forwarded[(forwarded.LastIndexOf(',') + 1)..].Trim();
            if (IPAddress.TryParse(last, out var client))
            {
                address = Normalize(client);
            }
        }

        if (address is null)
        {
            return "unknown";
        }

        return address.AddressFamily == AddressFamily.InterNetworkV6
            ? Convert.ToHexString(address.GetAddressBytes().AsSpan(0, 8))
            : address.ToString();
    }

    private static bool IsPrivate(IPAddress address)
    {
        if (IPAddress.IsLoopback(address) || address.IsIPv6UniqueLocal || address.IsIPv6LinkLocal)
        {
            return true;
        }

        if (address.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        var bytes = address.GetAddressBytes();
        return bytes[0] == 10 || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31) || (bytes[0] == 192 && bytes[1] == 168);
    }

    private static IPAddress? Normalize(IPAddress? address) =>
        address is { IsIPv4MappedToIPv6: true } ? address.MapToIPv4() : address;
}
