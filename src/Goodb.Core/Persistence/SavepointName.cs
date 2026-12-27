using System.Data.Common;
using System.Runtime.CompilerServices;

namespace Goodb.Core.Persistence;

/// <summary>
/// The name of the savepoint that stands for a unit in a transaction of the application (051). For who writes a
/// provider. Each unit of a connection has its own: with one name for all, a savepoint that is gone would be found in
/// that of another unit, and the work of a unit that failed would be taken for rolled back.
/// </summary>
public readonly record struct SavepointName
{
    private static readonly ConditionalWeakTable<DbConnection, StrongBox<int>> UnitCounts = [];

    private SavepointName(string value) => Value = value;

    /// <summary>The name, which needs no quotes in SQL.</summary>
    public string Value { get; }

    /// <summary>The name for the next unit of a connection, <c>goodb_unit_1</c> the first.</summary>
    /// <param name="connection">The connection of the driver.</param>
    /// <returns>A name that no other unit of this connection has.</returns>
    public static SavepointName NextOf(DbConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        var count = UnitCounts.GetValue(connection, static _ => new StrongBox<int>());

        return new SavepointName($"goodb_unit_{Interlocked.Increment(ref count.Value)}");
    }

    /// <summary>The name as text.</summary>
    /// <param name="self">The name.</param>
    public static implicit operator string(SavepointName self) => self.Value;
}
