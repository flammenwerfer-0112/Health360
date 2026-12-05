using Health360.Server.Auth;
using Health360.Server.Data;
using Npgsql;

namespace Health360.Server.Ai;

/// <summary>The consents an AI call needs before it may send a user's data to Claude (PLAN.md §2.5).</summary>
public interface IAiConsents
{
    /// <summary>
    /// True when the signed-in user's own profile has most recently granted <c>photo_ai</c>: no photo of theirs goes to
    /// Claude without it.
    /// </summary>
    Task<bool> HasPhotoAiAsync(SignedInUser user, CancellationToken cancellationToken);
}

/// <summary>
/// Reads <c>consents</c> as the signed-in user, so RLS applies. Consents are append-only, so a withdrawal is a later row
/// with <c>granted</c> false. "Later" has two readings: <c>decided_at</c> is the device's clock when the user decided,
/// and <c>created_at</c> is the server's clock when the row arrived (the app never sends it). A device with a slow clock,
/// or one that uploads an offline decision late, can make them disagree, so the check fails closed: consent is in force
/// only when the latest decision by both readings is a grant.
/// </summary>
public sealed class AiConsents(IUserDatabase db) : IAiConsents
{
    // The user's own profile only (not a managed one). No row is no consent.
    internal const string PhotoAiQuery = """
        with decisions as (
          select c.granted, c.decided_at, c.created_at, c.id
          from public.consents c
          join public.profiles p on p.id = c.profile_id
          where p.user_id = (select auth.uid()) and c.kind = 'photo_ai')
        select coalesce((select granted from decisions order by decided_at desc, created_at desc, id desc limit 1), false)
           and coalesce((select granted from decisions order by created_at desc, decided_at desc, id desc limit 1), false)
        """;

    public Task<bool> HasPhotoAiAsync(SignedInUser user, CancellationToken cancellationToken) =>
        db.RunAsync(user, async (connection, ct) =>
        {
            await using var command = new NpgsqlCommand(PhotoAiQuery, connection);
            return (bool)(await command.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        }, cancellationToken);
}
