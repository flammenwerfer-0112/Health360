using Health360.Server.Ai;
using Health360.Server.Auth;
using Health360.Server.Data;
using Health360.Server.Tests.Support;
using Npgsql;

namespace Health360.Server.Tests;

/// <summary>
/// The <c>photo_ai</c> consent check against a real migrated database (see <see cref="DatabaseFixture"/>), read as the
/// signed-in user so RLS applies.
/// </summary>
[Trait("Category", "Database")]
public sealed class AiConsentsTests(DatabaseFixture db) : IClassFixture<DatabaseFixture>, IAsyncLifetime
{
    private NpgsqlDataSource _api = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync()
    {
        Assert.SkipUnless(db.Available, $"Set {DatabaseFixture.EnvironmentVariable} to run the database tests.");
        _api = NpgsqlDataSource.Create(db.ApiConnectionString);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        if (_api is not null)
        {
            await DeleteConsentsAsync();
            await _api.DisposeAsync();
        }
    }

    private AiConsents Consents => new(new UserDatabase(_api));

    private static SignedInUser As(TestUser user) => new(user.UserId, $$"""{"sub":"{{user.UserId}}","role":"authenticated"}""");

    [Fact]
    public async Task No_decision_is_no_consent()
    {
        await DeleteConsentsAsync();

        Assert.False(await Consents.HasPhotoAiAsync(As(db.A!), Ct));
    }

    [Fact]
    public async Task The_latest_decision_is_the_one_in_force()
    {
        await DeleteConsentsAsync();
        var now = DateTimeOffset.UtcNow;

        await RecordAsync(db.A!.ProfileId, "photo_ai", granted: true, now.AddMinutes(-10));
        Assert.True(await Consents.HasPhotoAiAsync(As(db.A!), Ct));

        await RecordAsync(db.A!.ProfileId, "photo_ai", granted: false, now.AddMinutes(-5));
        Assert.False(await Consents.HasPhotoAiAsync(As(db.A!), Ct));

        // Recorded later, but decided before the withdrawal: the clocks disagree, so it fails closed.
        await RecordAsync(db.A!.ProfileId, "photo_ai", granted: true, now.AddMinutes(-7));
        Assert.False(await Consents.HasPhotoAiAsync(As(db.A!), Ct));
    }

    [Fact]
    public async Task A_withdrawal_from_a_slow_clock_still_withdraws()
    {
        await DeleteConsentsAsync();
        var now = DateTimeOffset.UtcNow;
        await RecordAsync(db.A!.ProfileId, "photo_ai", granted: true, now);
        Assert.True(await Consents.HasPhotoAiAsync(As(db.A!), Ct));

        // Withdrawn on a device whose clock is an hour behind: it arrives later but claims an earlier decision.
        await RecordAsync(db.A!.ProfileId, "photo_ai", granted: false, now.AddHours(-1));
        Assert.False(await Consents.HasPhotoAiAsync(As(db.A!), Ct));

        // Granted again, by both clocks: in force again.
        await RecordAsync(db.A!.ProfileId, "photo_ai", granted: true, now.AddMinutes(1));
        Assert.True(await Consents.HasPhotoAiAsync(As(db.A!), Ct));
    }

    [Fact]
    public async Task Only_the_users_own_photo_ai_consent_counts()
    {
        await DeleteConsentsAsync();
        await RecordAsync(db.A!.ProfileId, "ai_processing", granted: true, DateTimeOffset.UtcNow);
        await RecordAsync(db.B!.ProfileId, "photo_ai", granted: true, DateTimeOffset.UtcNow);

        Assert.False(await Consents.HasPhotoAiAsync(As(db.A!), Ct));
        Assert.True(await Consents.HasPhotoAiAsync(As(db.B!), Ct));
    }

    private async Task RecordAsync(Guid profileId, string kind, bool granted, DateTimeOffset decidedAt)
    {
        await using var admin = await db.OpenAdminAsync();
        await using var insert = new NpgsqlCommand(
            "insert into public.consents (profile_id, kind, version, granted, decided_at) values ($1, $2, '1', $3, $4)", admin);
        insert.Parameters.Add(new NpgsqlParameter { Value = profileId });
        insert.Parameters.Add(new NpgsqlParameter { Value = kind });
        insert.Parameters.Add(new NpgsqlParameter { Value = granted });
        insert.Parameters.Add(new NpgsqlParameter { Value = decidedAt });
        await insert.ExecuteNonQueryAsync(Ct);
    }

    private async Task DeleteConsentsAsync()
    {
        await using var admin = await db.OpenAdminAsync();
        await using var delete = new NpgsqlCommand("delete from public.consents where profile_id = any($1)", admin);
        delete.Parameters.Add(new NpgsqlParameter { Value = new[] { db.A!.ProfileId, db.B!.ProfileId } });
        await delete.ExecuteNonQueryAsync(Ct);
    }
}
