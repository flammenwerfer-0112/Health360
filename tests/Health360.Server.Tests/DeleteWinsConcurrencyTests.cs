using Health360.Server.Tests.Support;
using Npgsql;

namespace Health360.Server.Tests;

/// <summary>
/// Delete wins (ADR 0006) when the retried insert and the delete overlap: two sessions as the same user, the delete
/// still uncommitted while the upsert of the same id runs. pgTAP covers the sequential cases; it can't run two sessions.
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
            await Task.Delay(TimeSpan.FromMilliseconds(500), Ct);
            Assert.False(upsert.IsCompleted);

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

    // A weigh-in as PostgrestWriter.PutAsync uploads it: an upsert on the id.
    private const string Upsert =
        """
        insert into public.measurements (id, profile_id, metric_code, category, value, unit, value_canonical, measured_at,
                                         local_date, source)
        values ($1, $2, 'weight', 'body', 80, 'kg', 80, '2026-12-01T07:00:00Z', '2026-12-01', 'manual')
        on conflict (id) do update set value = excluded.value
        """;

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
