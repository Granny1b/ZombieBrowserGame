using System.Net;
using System.Net.Sockets;
using Game.Contracts.Api;
using Npgsql;

namespace Game.Api.Tests;

/// <summary>
/// The connection to PostgreSQL breaks while the API keeps running. Like <see cref="HealthDatabaseOutageTests"/>, but the
/// server stays up and a relay in front of it goes away, so it also runs without Docker.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Docker")]
public sealed class HealthDatabaseUnreachableTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Health_ConnectionBreaksAfterStartup_Returns503()
    {
        var direct = new NpgsqlConnectionStringBuilder(await postgres.CreateDatabaseAsync(Ct));
        using var relay = new Relay(direct.Host!, direct.Port);
        var through = new NpgsqlConnectionStringBuilder(direct.ConnectionString) { Host = "127.0.0.1", Port = relay.Port };
        await using var factory = ApiFactory.WithDatabase(through.ConnectionString, migrateOnStartup: true);
        using var client = factory.CreateClient();
        using (var before = await client.GetAsync(ApiRoutes.Health, Ct))
        {
            Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        }

        relay.Dispose();

        using var after = await client.GetAsync(ApiRoutes.Health, Ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, after.StatusCode);
        Assert.False((await HealthJson.ReadAsync(after, Ct)).database);
    }

    /// <summary>Passes TCP connections on until it is disposed, then cuts them all.</summary>
    private sealed class Relay : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly List<TcpClient> _clients = [];
        private bool _closed;

        public Relay(string host, int port)
        {
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = AcceptAsync(host, port);
        }

        public int Port { get; }

        public void Dispose()
        {
            lock (_clients)
            {
                _closed = true;
                _listener.Stop();
                _clients.ForEach(c => c.Dispose());
            }
        }

        private async Task AcceptAsync(string host, int port)
        {
            try
            {
                while (true)
                {
                    var near = await _listener.AcceptTcpClientAsync();
                    var far = new TcpClient();
                    lock (_clients)
                    {
                        _clients.AddRange([near, far]);
                        if (_closed)
                        {
                            near.Dispose();
                            far.Dispose();
                            return;
                        }
                    }

                    await far.ConnectAsync(host, port);
                    _ = CopyAsync(near, far);
                    _ = CopyAsync(far, near);
                }
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
            {
                // Closed.
            }
        }

        private static async Task CopyAsync(TcpClient from, TcpClient to)
        {
            try
            {
                await from.GetStream().CopyToAsync(to.GetStream());
                to.Client.Shutdown(SocketShutdown.Send);
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or InvalidOperationException)
            {
                // Closed.
            }
        }
    }
}
