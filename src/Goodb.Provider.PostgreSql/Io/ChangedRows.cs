using Npgsql;

namespace Goodb.Provider.PostgreSql.Io;

/// <summary>The rows that a statement changed.</summary>
internal static class ChangedRows
{
    /// <summary>
    /// None for a statement that PostgreSQL counts no row of, as <c>REFRESH</c> (099): the driver says -1 there.
    /// </summary>
    public static int Of(long counted) => (int)Math.Max(0L, counted);

    /// <inheritdoc cref="Of(long)"/>
    public static int Of(NpgsqlBatchCommand command) => Of((long)command.RecordsAffected);
}
