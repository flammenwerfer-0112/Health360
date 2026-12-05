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
/// Reads <c>consents</c> as the signed-in user, so RLS applies. Consents are append-only, so the latest decision is
/// the one in force; a withdrawal is a later row with <c>granted</c> false.
/// </summary>
public sealed class AiConsents(IUserDatabase db) : IAiConsents
{
    // The latest decision for the user's own profile (not a managed one), by when it was made; ties go to the row
    // recorded last. No row is no consent.
    internal const string PhotoAiQuery = """
        select coalesce((
          select c.granted
          from public.consents c
          join public.profiles p on p.id = c.profile_id
          where p.user_id = (select auth.uid()) and c.kind = 'photo_ai'
          order by c.decided_at desc, c.created_at desc, c.id desc
          limit 1), false)
        """;

    public Task<bool> HasPhotoAiAsync(SignedInUser user, CancellationToken cancellationToken) =>
        db.RunAsync(user, async (connection, ct) =>
        {
            await using var command = new NpgsqlCommand(PhotoAiQuery, connection);
            return (bool)(await command.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        }, cancellationToken);
}
