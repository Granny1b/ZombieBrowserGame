using System.Net;
using Game.Api.Http;
using Microsoft.AspNetCore.Http;

namespace Game.Api.Tests.Persistence;

/// <summary>Who a rate limit counts (ADR 010 P2).</summary>
public sealed class ClientAddressTests
{
    [Theory]
    [InlineData("172.18.0.5", "203.0.113.7", "203.0.113.7")] // our proxy
    [InlineData("::ffff:172.18.0.5", "203.0.113.7", "203.0.113.7")]
    [InlineData("127.0.0.1", "198.51.100.1, 203.0.113.7", "203.0.113.7")] // only what the proxy wrote
    [InlineData("203.0.113.9", "203.0.113.7", "203.0.113.9")] // not our proxy: not believed
    [InlineData("172.18.0.5", "", "172.18.0.5")]
    [InlineData("172.18.0.5", "nonsense", "172.18.0.5")]
    [InlineData("172.32.0.5", "203.0.113.7", "172.32.0.5")] // just outside the private range
    [InlineData("10.1.2.3", "2001:db8:1:2:3:4:5:6", "20010DB800010002")]
    [InlineData("2001:db8:1:2::9", "", "20010DB800010002")] // one key per /64
    [InlineData(null, "", "unknown")]
    public void KeyOf_IsTheClientBehindOurProxy(string? connection, string forwarded, string expected)
    {
        var http = new DefaultHttpContext();
        http.Connection.RemoteIpAddress = connection is null ? null : IPAddress.Parse(connection);
        http.Request.Headers["X-Forwarded-For"] = forwarded;

        Assert.Equal(expected, ClientAddress.KeyOf(http));
    }
}
