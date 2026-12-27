using System.Data.Common;
using System.Runtime.CompilerServices;

namespace Goodb.Core.Persistence;

/// <summary>
/// The names of the savepoints that stand for units in a transaction of the application (051). For who writes a
/// provider. Each unit of a connection has its own: with one name for all, a savepoint that is gone would be found in
/// that of another unit, and the work of a unit that failed would be taken for rolled back.
/// </summary>
public static class UnitSavepoints
{
    private static readonly ConditionalWeakTable<DbConnection, StrongBox<int>> UnitCounts = [];

    /// <summary>The name for the next unit of a connection, <c>goodb_unit_1</c> the first.</summary>
    /// <param name="connection">The connection of the driver.</param>
    /// <returns>A name that no other unit of this connection has.</returns>
    public static string NextName(DbConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        var count = UnitCounts.GetValue(connection, static _ => new StrongBox<int>());

        return $"goodb_unit_{Interlocked.Increment(ref count.Value)}";
    }
}
