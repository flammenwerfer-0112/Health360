using PowerSync.Common.DB;

namespace Health360.LocalDb;

/// <summary>
/// Reads a column that may be NULL into a property that can't be. PowerSync's local tables are views whose columns
/// are all nullable, whatever Postgres says, and its own <c>GetString</c>, <c>GetLong</c> and <c>GetDouble</c> throw
/// on NULL. One incomplete row must not fail a whole list or end a watched query.
/// </summary>
public static class QueryRows
{
    public static string GetStringOr(this IQueryRow row, string column, string fallback)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.GetStringOrNull(column) ?? fallback;
    }

    public static long GetLongOrZero(this IQueryRow row, string column)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.GetLongOrNull(column) ?? 0;
    }

    public static double GetDoubleOrZero(this IQueryRow row, string column)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.GetDoubleOrNull(column) ?? 0;
    }
}
