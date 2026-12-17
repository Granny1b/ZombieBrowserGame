using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace Game.Api.GameServers;

/// <summary>
/// Since when a game server could have been heard: the start of this process, or the last time PostgreSQL could not be
/// reached. Before that, silence says nothing about the server (ADR 010 P4).
/// </summary>
internal sealed class DatabaseWatch(TimeProvider time) : DbCommandInterceptor, IDbConnectionInterceptor
{
    private long _since = time.GetUtcNow().UtcTicks;

    public DateTimeOffset Since => new(Interlocked.Read(ref _since), TimeSpan.Zero);

    public void ConnectionFailed(DbConnection connection, ConnectionErrorEventData eventData) => Reset();

    public Task ConnectionFailedAsync(
        DbConnection connection, ConnectionErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        Reset();
        return Task.CompletedTask;
    }

    public override void CommandFailed(DbCommand command, CommandErrorEventData eventData) => Look(eventData.Exception);

    public override Task CommandFailedAsync(
        DbCommand command, CommandErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        Look(eventData.Exception);
        return Task.CompletedTask;
    }

    /// <summary>An answer from PostgreSQL that it does not like the command is not an outage; that it shuts down is (57P).</summary>
    private void Look(Exception exception)
    {
        if (exception is NpgsqlException and not PostgresException
            or PostgresException { SqlState: ['5', '7', 'P', ..] })
        {
            Reset();
        }
    }

    private void Reset() => Interlocked.Exchange(ref _since, time.GetUtcNow().UtcTicks);
}
