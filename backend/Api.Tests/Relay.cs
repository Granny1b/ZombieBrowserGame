using System.Net;
using System.Net.Sockets;
using Npgsql;

namespace Game.Api.Tests;

/// <summary>A way to PostgreSQL that a test can cut and mend: passes TCP connections on.</summary>
internal sealed class Relay : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly List<TcpClient> _clients = [];
    private bool _cut;

    public Relay(string connectionString)
    {
        var direct = new NpgsqlConnectionStringBuilder(connectionString);
        _listener.Start();
        _ = AcceptAsync(direct.Host!, direct.Port);
        ConnectionString = new NpgsqlConnectionStringBuilder(connectionString)
        {
            Host = "127.0.0.1", Port = ((IPEndPoint)_listener.LocalEndpoint).Port,
        }.ConnectionString;
    }

    /// <summary>The same database, through the relay.</summary>
    public string ConnectionString { get; }

    /// <summary>True: every connection is closed, and new ones at once.</summary>
    public bool Cut
    {
        set
        {
            lock (_clients)
            {
                _cut = value;
                if (value)
                {
                    _clients.ForEach(c => c.Dispose());
                    _clients.Clear();
                }
            }
        }
    }

    public void Dispose()
    {
        Cut = true;
        _listener.Dispose();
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
                    if (_cut)
                    {
                        near.Dispose();
                        far.Dispose();
                        continue;
                    }

                    _clients.AddRange([near, far]);
                }

                _ = PassAsync(near, far, host, port);
            }
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            // Closed.
        }
    }

    private static async Task PassAsync(TcpClient near, TcpClient far, string host, int port)
    {
        try
        {
            await far.ConnectAsync(host, port);
            await Task.WhenAll(CopyAsync(near, far), CopyAsync(far, near));
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException or NullReferenceException)
        {
            near.Dispose(); // Closed.
        }
    }

    private static async Task CopyAsync(TcpClient from, TcpClient to)
    {
        try
        {
            await from.GetStream().CopyToAsync(to.GetStream());
            to.Client.Shutdown(SocketShutdown.Send);
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or InvalidOperationException or NullReferenceException)
        {
            // Closed.
        }
    }
}
