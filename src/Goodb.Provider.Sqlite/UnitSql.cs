using Goodb.Core.Persistence;

namespace Goodb.Provider.Sqlite;

/// <summary>The statements of what a session begins and has to end.</summary>
internal sealed record UnitSql(string Begin, string Commit, string Rollback, string? Release = null)
{
    // Immediate, not deferred: the write lock is taken at the start, where it can be waited for. Two deferred
    // transactions that read and then write block each other in a way no wait solves.
    public static UnitSql Transaction { get; } = new("BEGIN IMMEDIATE", "COMMIT", "ROLLBACK");

    /// <summary>
    /// For a session in a transaction of the application, which it neither commits nor rolls back. A savepoint that was
    /// rolled back to stays until it is released, and the release is refused while a write is pending.
    /// </summary>
    public static UnitSql Savepoint(SavepointName name) =>
        new(
            $"SAVEPOINT {name.Value}",
            $"RELEASE {name.Value}",
            $"ROLLBACK TO {name.Value}",
            $"RELEASE {name.Value}"
        );
}
