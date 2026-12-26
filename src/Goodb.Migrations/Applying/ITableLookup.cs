using Goodb.Migrations.Translation;

namespace Goodb.Migrations.Applying;

/// <summary>What a database has of a table that a baseline records as made.</summary>
/// <param name="Missing">The table, or its columns, that are not there.</param>
/// <param name="Notes">What is not there, or is still there, and does not stop a baseline.</param>
internal sealed record TableFindings(IReadOnlyList<string> Missing, IReadOnlyList<string> Notes)
{
    /// <summary>
    /// The policy of its entity (041) that the database could hold and does not, as the schema has it. A policy that the
    /// database has no way to hold is among the <see cref="Notes"/>.
    /// </summary>
    public IReadOnlyList<LackingPolicy> Lacking { get; init; } = [];
}

/// <summary>A policy that a table does not have as the schema says it.</summary>
internal sealed record LackingPolicy(string Table, string Name);

/// <summary>Looks in a database for the tables of a replayed schema (031, "baseline").</summary>
internal interface ITableLookup
{
    /// <param name="table">A table of the replayed state.</param>
    /// <param name="isLive">Whether its entity is in the schema, and not kept.</param>
    /// <param name="keptColumns">The names of its columns that are kept.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    ValueTask<TableFindings> LookForAsync(
        PhysicalTable table,
        bool isLive,
        IReadOnlySet<string> keptColumns,
        CancellationToken cancellationToken
    );
}
