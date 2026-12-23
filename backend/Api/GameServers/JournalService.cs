using System.Text.Json;
using Game.Api.Data;
using Game.Api.Http;
using Game.Contracts.Common;
using Game.Contracts.GameServer;
using Game.Contracts.Items;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Game.Api.GameServers;

/// <summary>Stores what happened on a game server: whole batches, in order, each once (ADR 010 P6, P7).</summary>
internal sealed partial class JournalService(AppDbContext db, RunService runs, TimeProvider time, ILogger<JournalService> logger)
{
    /// <summary>
    /// The kinds of entry this API takes beyond the first ones, sent when a run starts and with every answer to a batch. A game
    /// server sends such a kind only after it was listed here, so list one in the same change that stores it.
    /// </summary>
    public static readonly string[] ExtraKinds = [JournalKinds.Mission];

    /// <summary>
    /// Null: there is no such run. Otherwise <see cref="JournalResponse.code"/> tells whether it was refused. Every answer
    /// lists the reasons this API takes beyond the first ones (ADR 021 T6), so a game server learns at its next batch that an
    /// API was rolled back, not only when its run starts again.
    /// </summary>
    public async Task<JournalResponse?> StoreAsync(Guid runId, JournalRequest request, CancellationToken cancellationToken)
    {
        if (await StoreBatchAsync(runId, request, cancellationToken) is not { } answer)
        {
            return null;
        }

        answer.reasons = RunService.ExtraReasons;
        answer.kinds = ExtraKinds;
        return answer;
    }

    private async Task<JournalResponse?> StoreBatchAsync(Guid runId, JournalRequest request, CancellationToken cancellationToken)
    {
        var entries = request.entries ?? [];
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // The lock puts the batches of one run in order, and keeps its sessions as they are: joins take it too.
        if (await runs.LockAsync(runId, cancellationToken) is not { } run)
        {
            return null;
        }

        var stored = run.LastJournalSeq;
        if (run.EndedAt is not null)
        {
            return new JournalResponse
            {
                lastSeq = stored, code = ApiErrorCodes.RunEnded, error = $"This run has ended ({run.EndReason}).",
            };
        }

        run.LastSeenAt = time.GetUtcNow();
        var isNext = request.firstSeq == stored + 1;
        var isOld = !isNext && entries.Length > 0 && request.firstSeq >= 1 && request.firstSeq <= stored - entries.Length + 1;
        if (!isNext || entries.Length == 0)
        {
            // Nothing to store: a repeated batch, a sign of life, or one that does not fit. It was heard from all the same.
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return isNext || isOld
                ? new JournalResponse { lastSeq = stored, code = "", error = "" }
                : new JournalResponse
                {
                    lastSeq = stored, code = ApiErrorCodes.JournalOrder,
                    error = $"The batch starts at {request.firstSeq} and has {entries.Length} entries, but {stored + 1} is next.",
                };
        }

        string problem;
        try
        {
            var (loaded, wrong) = await ReplayAsync(run, request.firstSeq, entries, cancellationToken);
            if (wrong is null)
            {
                run.LastJournalSeq = stored + entries.Length;
                await WriteAsync(run, loaded!, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return new JournalResponse { lastSeq = run.LastJournalSeq, code = "", error = "", skippedStates = loaded!.Replay.SkippedStates };
            }

            problem = wrong;
        }
        catch (Exception ex) when (ConstraintOf(ex) is { } constraint)
        {
            // The last line of defence: the checks above should have seen it.
            problem = $"the database refused it ({constraint})";
        }

        await transaction.RollbackAsync(cancellationToken);
        db.ChangeTracker.Clear();
        await RecordRefusalAsync(runId, request, problem, cancellationToken);
        LogRefused(logger, run.ServerId, runId, request.firstSeq, entries.Length, problem);
        return new JournalResponse { lastSeq = stored, code = ApiErrorCodes.JournalInvalid, error = problem };
    }

    /// <summary>Plays the batch in memory. Gives the result, or what is wrong.</summary>
    private async Task<(Loaded? Result, string? Problem)> ReplayAsync(
        GameServerRun run, long firstSeq, JournalEntryDto[] dtos, CancellationToken cancellationToken)
    {
        var entries = new JournalEntry[dtos.Length];
        for (var i = 0; i < dtos.Length; i++)
        {
            var (entry, problem) = JournalEntry.Parse(dtos[i]);
            if (entry is null)
            {
                return (null, $"entry {firstSeq + i}: {problem}");
            }

            entries[i] = entry;
        }

        // Everything the batch can touch: the items it names, and whatever else its characters and stashes hold, to see
        // that no slot is used twice and that the dead own nothing.
        var itemIds = new HashSet<Guid>();
        var characters = new HashSet<Guid>();
        var stashes = new HashSet<Guid>();
        foreach (var entry in entries)
        {
            characters.Add(entry.CharacterId);
            if (entry.Item is { } item)
            {
                itemIds.Add(item.ItemId);
                AddOwner(item.Before);
                AddOwner(item.After);
            }
        }

        var items = await db.ItemInstances
            .Where(i => itemIds.Contains(i.Id)
                || (i.CharacterId != null && characters.Contains(i.CharacterId.Value))
                || (i.StashAccountId != null && stashes.Contains(i.StashAccountId.Value)))
            .ToListAsync(cancellationToken);
        itemIds.ExceptWith(items.Select(i => i.Id));
        var usedIds = itemIds.Count == 0
            ? []
            : await db.ItemAudit.Where(a => a.First && itemIds.Contains(a.ItemId)).Select(a => a.ItemId).ToListAsync(cancellationToken);
        var sessions = await (
            from session in db.WorldSessions
            join character in db.Characters on session.CharacterId equals character.Id
            where session.RunId == run.Id && session.EndedAt == null
            select new { session, character }).ToListAsync(cancellationToken);

        var replay = new JournalReplay(
            run.Id, time.GetUtcNow(), sessions.Select(s => (s.session, s.character)), items, usedIds);
        for (var i = 0; i < entries.Length; i++)
        {
            if (replay.Apply(entries[i], firstSeq + i) is { } problem)
            {
                return (null, $"entry {firstSeq + i}: {problem}");
            }
        }

        return (new Loaded(
            replay, items.ToDictionary(i => i.Id), sessions.ToDictionary(s => s.character.Id, s => (s.session, s.character))), replay.Finish());

        void AddOwner(ItemValue? value)
        {
            if (value?.Owner == ItemOwners.Character)
            {
                characters.Add(value.OwnerId);
            }
            else if (value?.Owner == ItemOwners.Stash)
            {
                stashes.Add(value.OwnerId);
            }
        }
    }

    /// <summary>The batch played on these rows. Not looked up in <c>DbSet.Local</c>: that compares every row each time.</summary>
    private sealed record Loaded(
        JournalReplay Replay, Dictionary<Guid, ItemInstance> Items, Dictionary<Guid, (WorldSession Session, Character Character)> Visitors);

    /// <summary>Writes the result. The rows were loaded by <see cref="ReplayAsync"/> in this transaction.</summary>
    private async Task WriteAsync(GameServerRun run, Loaded loaded, CancellationToken cancellationToken)
    {
        var replay = loaded.Replay;
        var now = run.LastSeenAt;
        foreach (var (id, item) in replay.Items)
        {
            if (!item.IsStored)
            {
                if (item.Now is { } born)
                {
                    var row = new ItemInstance { Id = id, DefinitionId = item.DefinitionId };
                    born.WriteTo(row, run.Id, now);
                    db.ItemInstances.Add(row);
                }

                continue;
            }

            var existing = loaded.Items[id];
            if (item.Now is null)
            {
                db.ItemInstances.Remove(existing);
            }
            else if (item.Now != ItemValue.Of(existing, run.Id))
            {
                item.Now.WriteTo(existing, run.Id, now);
            }
        }

        foreach (var (id, visitor) in replay.Characters)
        {
            var (session, character) = loaded.Visitors[id];
            character.KitDue = visitor.KitDue;
            character.Deaths += visitor.Deaths;
            if (visitor.Deaths > 0)
            {
                character.StateAt = null;
                character.MapId = null;

                // A new life starts full and not bleeding (ADR 023 D1), also when no checkpoint of it follows.
                character.Food = GameServerRules.FullNeeds;
                character.Water = GameServerRules.FullNeeds;
                character.Bleeding = false;
                character.NeedsAt = null;
            }

            if (visitor.State is { } state)
            {
                // The needs stored belong to the last checkpoint, unless the API version before them wrote one after.
                var needsCurrent = character.NeedsAt == character.StateAt;
                character.StateAt = now;
                character.MapId = run.MapId;
                character.PosX = state.x;
                character.PosY = state.y;
                character.PosZ = state.z;
                character.Yaw = state.yaw;
                character.HealthCentiHp = state.healthCentiHp;
                if (state.hasNeeds)
                {
                    character.Food = state.food;
                    character.Water = state.water;
                    character.Bleeding = state.bleeding;
                    character.NeedsAt = now;
                }
                else
                {
                    // Without them (an older game server) what is stored stays: its 0 would mean starving. Stale ones stay
                    // stale, as null: an old stamp could match a later checkpoint's.
                    character.NeedsAt = needsCurrent ? now : null;
                }
            }

            if (visitor.Left)
            {
                session.EndedAt = now;
                session.EndReason = EndReasons.Left;
            }
        }

        await WriteMissionsAsync(replay, now, cancellationToken);
        db.ItemAudit.AddRange(replay.Audit);
        await db.SaveChangesAsync(cancellationToken);

        // The slot constraints wait for the end of the transaction; ask now, where the answer can still be handled.
        await db.Database.ExecuteSqlAsync($"SET CONSTRAINTS ALL IMMEDIATE", cancellationToken);
    }

    /// <summary>Only the run that has the character writes its missions, and its lock is held (ADR 039).</summary>
    private async Task WriteMissionsAsync(JournalReplay replay, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var characters = replay.Characters.Where(c => c.Value.Missions.Count > 0).Select(c => c.Key).ToList();
        if (characters.Count == 0)
        {
            return;
        }

        var stored = await db.CharacterMissions.Where(m => characters.Contains(m.CharacterId))
            .ToDictionaryAsync(m => (m.CharacterId, m.MissionId), cancellationToken);
        foreach (var character in characters)
        {
            foreach (var mission in replay.Characters[character].Missions.Values)
            {
                var row = stored.GetValueOrDefault((character, mission.MissionId));
                if (mission is { Step: null, OpenAgainAt: null })
                {
                    if (row is not null)
                    {
                        db.CharacterMissions.Remove(row); // as if it had never begun
                    }

                    continue;
                }

                if (row is null)
                {
                    db.CharacterMissions.Add(row = new CharacterMission { CharacterId = character, MissionId = mission.MissionId });
                }

                (row.Step, row.OpenAgainAt, row.UpdatedAt) = (mission.Step, mission.OpenAgainAt, now);
            }
        }
    }

    /// <summary>Kept once per place in the journal, however often the server repeats it.</summary>
    private async Task RecordRefusalAsync(Guid runId, JournalRequest request, string problem, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Serialize(request, JsonBody.Options);
        await db.Database.ExecuteSqlAsync(
            $"""
             INSERT INTO journal_refusals (run_id, first_seq, error, payload, at)
             VALUES ({runId}, {request.firstSeq}, {problem}, {payload}::json, {time.GetUtcNow()})
             ON CONFLICT (run_id, first_seq) DO NOTHING
             """, cancellationToken);
    }

    /// <summary>The name of the violated constraint when the database refused the data itself (SQLSTATE class 23).</summary>
    private static string? ConstraintOf(Exception exception) =>
        (exception as PostgresException ?? exception.InnerException as PostgresException) is { } error
        && error.SqlState.StartsWith("23", StringComparison.Ordinal)
            ? error.ConstraintName ?? error.SqlState
            : null;

    [LoggerMessage(Level = LogLevel.Error,
        Message = "Journal of server {ServerId}, run {RunId}: refused {Count} entries from {FirstSeq}: {Problem}")]
    private static partial void LogRefused(ILogger logger, string serverId, Guid runId, long firstSeq, int count, string problem);
}
