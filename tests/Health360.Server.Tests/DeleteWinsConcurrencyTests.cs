using Health360.Server.Tests.Support;
using Npgsql;

namespace Health360.Server.Tests;

/// <summary>
/// Delete wins (ADR 0006) when the retried insert and the delete overlap: two sessions as the same user, the delete
/// or an insert of the same id still uncommitted while the upsert runs. pgTAP covers the sequential cases; it can't run two sessions.
/// </summary>
[Trait("Category", "Database")]
public sealed class DeleteWinsConcurrencyTests(DatabaseFixture db) : IClassFixture<DatabaseFixture>, IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync()
    {
        Assert.SkipUnless(db.Available, $"Set {DatabaseFixture.EnvironmentVariable} to run the database tests.");
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task An_upsert_that_waits_on_an_uncommitted_delete_does_not_bring_the_row_back()
    {
        var user = db.A!;
        var id = Guid.CreateVersion7();
        await using var deleting = await db.OpenAdminAsync();
        await using var retrying = await db.OpenAdminAsync();
        try
        {
            await using (var setup = await BeginAsUserAsync(deleting, user))
            {
                await ExecuteAsync(deleting, setup, Upsert, id, user.ProfileId);
                await setup.CommitAsync(Ct);
            }

            await using var delete = await BeginAsUserAsync(deleting, user);
            await ExecuteAsync(deleting, delete, "delete from public.measurements where id = $1", id);

            await using var retry = await BeginAsUserAsync(retrying, user);
            var upsert = ExecuteAsync(retrying, retry, Upsert, id, user.ProfileId);
            // The upsert must be waiting on the deleted row, not done already.
            await WaitUntilBlockedAsync(retrying.ProcessID, upsert);

            await delete.CommitAsync(Ct);
            await upsert.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            await retry.CommitAsync(Ct);

            await using var count = new NpgsqlCommand("select count(*) from public.measurements where id = $1", deleting)
            {
                Parameters = { new() { Value = id } },
            };
            Assert.Equal(0L, await count.ExecuteScalarAsync(Ct));
        }
        finally
        {
            foreach (var sql in new[] { "delete from public.measurements where id = $1", "delete from private.deleted_rows where row_id = $1" })
            {
                await using var cleanUp = new NpgsqlCommand(sql, deleting) { Parameters = { new() { Value = id } } };
                await cleanUp.ExecuteNonQueryAsync(Ct);
            }
        }
    }

    [Fact]
    public async Task An_upsert_that_waits_on_an_uncommitted_insert_does_not_bring_back_a_row_deleted_before_it_resumes()
    {
        // The retry's skip check runs before the row exists, so there is nothing to lock and no tombstone yet. It then
        // waits on the uncommitted insert of the same id, which is deleted before the retry resumes and finds no conflict.
        var user = db.A!;
        var id = Guid.CreateVersion7();
        await using var inserting = await db.OpenAdminAsync();
        await using var retrying = await db.OpenAdminAsync();
        try
        {
            await using var insert = await BeginAsUserAsync(inserting, user);
            await ExecuteAsync(inserting, insert, Upsert, id, user.ProfileId);

            await using var retry = await BeginAsUserAsync(retrying, user);
            var upsert = ExecuteAsync(retrying, retry, Upsert, id, user.ProfileId);
            await WaitUntilBlockedAsync(retrying.ProcessID, upsert);

            await ExecuteAsync(inserting, insert, "delete from public.measurements where id = $1", id);
            await insert.CommitAsync(Ct);
            await upsert.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            await retry.CommitAsync(Ct);

            await using var count = new NpgsqlCommand("select count(*) from public.measurements where id = $1", inserting)
            {
                Parameters = { new() { Value = id } },
            };
            Assert.Equal(0L, await count.ExecuteScalarAsync(Ct));
        }
        finally
        {
            foreach (var sql in new[] { "delete from public.measurements where id = $1", "delete from private.deleted_rows where row_id = $1" })
            {
                await using var cleanUp = new NpgsqlCommand(sql, inserting) { Parameters = { new() { Value = id } } };
                await cleanUp.ExecuteNonQueryAsync(Ct);
            }
        }
    }

    [Fact]
    public async Task Concurrent_upserts_of_the_same_row_do_not_deadlock()
    {
        var user = db.A!;
        var id = Guid.CreateVersion7();
        const int Devices = 8;
        var connections = new List<NpgsqlConnection>();
        try
        {
            for (var i = 0; i < Devices; i++)
            {
                connections.Add(await db.OpenAdminAsync());
            }

            await using (var setup = await BeginAsUserAsync(connections[0], user))
            {
                await ExecuteAsync(connections[0], setup, Upsert, id, user.ProfileId);
                await setup.CommitAsync(Ct);
            }

            // PostgREST's merge-duplicates sets every column it was sent, the id included, so the upsert locks the row
            // as for a key update. Many rounds of several devices replaying the same row at once.
            for (var round = 0; round < 25; round++)
            {
                await Task.WhenAll(connections.Select(async connection =>
                {
                    await using var transaction = await BeginAsUserAsync(connection, user);
                    await ExecuteAsync(connection, transaction, UpsertWithId, id, user.ProfileId);
                    await transaction.CommitAsync(Ct);
                }));
            }
        }
        finally
        {
            foreach (var sql in new[] { "delete from public.measurements where id = $1", "delete from private.deleted_rows where row_id = $1" })
            {
                await using var cleanUp = new NpgsqlCommand(sql, connections[0]) { Parameters = { new() { Value = id } } };
                await cleanUp.ExecuteNonQueryAsync(Ct);
            }

            foreach (var connection in connections)
            {
                await connection.DisposeAsync();
            }
        }
    }

    // As PostgREST writes a merge-duplicates upsert: every column sent is set from the proposed row, id included.
    private const string UpsertWithId =
        """
        insert into public.measurements (id, profile_id, metric_code, category, value, unit, value_canonical, measured_at,
                                         local_date, source)
        values ($1, $2, 'weight', 'body', 80, 'kg', 80, '2026-12-01T07:00:00Z', '2026-12-01', 'manual')
        on conflict (id) do update set id = excluded.id, profile_id = excluded.profile_id, value = excluded.value
        """;

    // A weigh-in as PostgrestWriter.PutAsync uploads it: an upsert on the id.
    private const string Upsert =
        """
        insert into public.measurements (id, profile_id, metric_code, category, value, unit, value_canonical, measured_at,
                                         local_date, source)
        values ($1, $2, 'weight', 'body', 80, 'kg', 80, '2026-12-01T07:00:00Z', '2026-12-01', 'manual')
        on conflict (id) do update set value = excluded.value
        """;

    // Waits until the backend running a statement is blocked on a lock, so the test's next step is known to come after
    // that statement has started and reached the wait.
    private async Task WaitUntilBlockedAsync(int backend, Task statement)
    {
        await using var watcher = await db.OpenAdminAsync();
        for (var attempt = 0; attempt < 100; attempt++)
        {
            Assert.False(statement.IsCompleted, "The statement finished instead of waiting on the other transaction.");
            await using var check = new NpgsqlCommand("select wait_event_type = 'Lock' from pg_stat_activity where pid = $1", watcher)
            {
                Parameters = { new() { Value = backend } },
            };
            if (await check.ExecuteScalarAsync(Ct) is true)
            {
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(50), Ct);
        }

        Assert.Fail("The statement never waited on the other transaction.");
    }

    private static async Task<NpgsqlTransaction> BeginAsUserAsync(NpgsqlConnection connection, TestUser user)
    {
        var transaction = await connection.BeginTransactionAsync(Ct);
        await ExecuteAsync(connection, transaction, "select set_config('request.jwt.claims', $1, true)",
            $$"""{"sub":"{{user.UserId}}","role":"authenticated"}""");
        await ExecuteAsync(connection, transaction, "set local role authenticated");
        return transaction;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, params object[] values)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        foreach (var value in values)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = value });
        }

        await command.ExecuteNonQueryAsync(Ct);
    }
}
