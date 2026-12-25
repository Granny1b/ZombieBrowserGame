using System.Net;
using System.Net.Sockets;
using Game.Api.Health;
using Game.Api.Tests.Persistence;
using Game.Contracts.Api;
using Game.Contracts.Health;

namespace Game.Api.Tests;

/// <summary>
/// Behaviour when PostgreSQL is unreachable or not configured. Needs no Docker: the connection string points
/// at a closed loopback port, so every connection attempt is refused immediately.
/// </summary>
public sealed class HealthWithoutDatabaseTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Health_DatabaseUnreachable_Returns503AndDatabaseFalse()
    {
        await using var factory = ApiFactory.WithDatabase(ApiFactory.UnreachableConnectionString(), migrateOnStartup: false);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(ApiRoutes.Health, Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var health = await ReadHealthAsync(response);
        Assert.Equal(HealthStatus.Degraded, health.status);
        Assert.False(health.database);
        Assert.Equal("api", health.service);
    }

    [Fact]
    public async Task Health_ConnectionStringMissing_Returns503()
    {
        await using var factory = new ApiFactory(new Dictionary<string, string?> { ["ConnectionStrings:Default"] = "" });
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(ApiRoutes.Health, Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.False((await ReadHealthAsync(response)).database);
    }

    /// <summary>
    /// The route is public: many callers must not take the connections from the players. The database here takes a connection
    /// and never answers.
    /// </summary>
    [Fact]
    public async Task Health_ManyAtOnce_AreOneConnection_AndNobodyWhoGivesUpEndsIt()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var taken = new List<Socket>();
        var first = new TaskCompletionSource();
        var accepting = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    var socket = await listener.AcceptSocketAsync(Ct);
                    lock (taken)
                    {
                        taken.Add(socket);
                    }

                    first.TrySetResult();
                }
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException or OperationCanceledException)
            {
                // the end of the test
            }
        }, Ct);
        int Count()
        {
            lock (taken)
            {
                return taken.Count;
            }
        }

        var clock = new TestClock();
        await using var factory = new ApiFactory(
            new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] =
                    // No encryption asked for: else the driver may try once more without it just before its time is up, and this test
                    // counts what the probe does.
                    $"Host=127.0.0.1;Port={((IPEndPoint)listener.LocalEndpoint).Port};Database=silent;Username=nobody;Password=not-a-secret;"
                    + "SSL Mode=Disable;GSS Encryption Mode=Disable",
                ["Database:HealthCheckTimeoutSeconds"] = "2",
            },
            clock);
        using var client = factory.CreateClient();

        using var impatient = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var givesUp = client.GetAsync(ApiRoutes.Health, impatient.Token);
        await first.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        var others = Enumerable.Range(0, 40).Select(_ => client.GetAsync(ApiRoutes.Health, Ct)).ToList();
        await impatient.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => givesUp);
        foreach (var response in await Task.WhenAll(others))
        {
            using (response)
            {
                Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            }
        }

        using (await client.GetAsync(ApiRoutes.Health, Ct))
        {
            Assert.Equal(1, Count()); // the answer is kept
        }

        clock.Advance(DatabaseProbe.KeptFor.TotalSeconds);
        using (await client.GetAsync(ApiRoutes.Health, Ct))
        {
            Assert.Equal(2, Count()); // and asked for anew after that
        }

        listener.Stop();
        await accepting;
        taken.ForEach(s => s.Dispose());
    }

    [Fact]
    public async Task Liveness_Returns200_EvenWhenDatabaseUnreachable()
    {
        await using var factory = ApiFactory.WithDatabase(ApiFactory.UnreachableConnectionString(), migrateOnStartup: false);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(ApiRoutes.HealthLive, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("ok", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task MigrateOnStartup_DatabaseUnreachable_StartupFails()
    {
        await using var factory = new ApiFactory(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = ApiFactory.UnreachableConnectionString(),
            ["Database:MigrateOnStartup"] = "true",
            ["Database:MigrateMaxAttempts"] = "2",
            ["Database:MigrateRetryDelaySeconds"] = "0",
        });

        Assert.ThrowsAny<Exception>(() => factory.CreateClient());
    }

    [Fact]
    public async Task MigrateOnStartup_ConnectionStringMissing_FailsWithoutRetrying()
    {
        // Retries are configured to take far longer than the assertion allows, so passing proves no retry happened.
        await using var factory = new ApiFactory(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = "",
            ["Database:MigrateOnStartup"] = "true",
            ["Database:MigrateMaxAttempts"] = "5",
            ["Database:MigrateRetryDelaySeconds"] = "30",
        });

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var ex = Assert.ThrowsAny<Exception>(() => factory.CreateClient());
        stopwatch.Stop();

        Assert.Contains("ConnectionStrings__Default", ex.ToString(), StringComparison.Ordinal);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(20), $"Startup took {stopwatch.Elapsed}; it should not retry.");
    }

    private static Task<HealthResponse> ReadHealthAsync(HttpResponseMessage response) =>
        HealthJson.ReadAsync(response, Ct);
}
