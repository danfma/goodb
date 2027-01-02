using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Ir;

namespace Goodb.Migrations.Applying;

/// <summary>What a database has of a table that a baseline records as made.</summary>
/// <param name="Missing">The table, or its columns, that are not there.</param>
/// <param name="Notes">What is not there, or is still there, and does not stop a baseline.</param>
internal sealed record TableFindings(IReadOnlyList<string> Missing, IReadOnlyList<string> Notes);

/// <summary>What a database has of a table.</summary>
/// <param name="Name">The table, as the database names it.</param>
/// <param name="Columns">The columns of it that are there; null when the table is not.</param>
internal sealed record FoundColumns(string Name, IReadOnlySet<string>? Columns)
{
    /// <summary>Whether the table has row level security enabled, with a policy or without one (#465).</summary>
    public bool HasRowSecurity { get; init; }
}

/// <summary>Looks in a database for the tables of a replayed schema (031, "baseline"; 049, external entities).</summary>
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

    /// <summary>Which columns of a table are in the database, and whether it has row level security.</summary>
    /// <param name="table">A table of the replayed state.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    ValueTask<FoundColumns> ColumnsThereAsync(
        PhysicalTable table,
        CancellationToken cancellationToken
    );

    /// <summary>What keeps a column from being the one that the database is to compute and keep (116).</summary>
    /// <param name="table">The table of the column.</param>
    /// <param name="column">The column as it is declared.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    ValueTask<ComputedColumnFindings> ComputedColumnAsync(
        TableRef table,
        ColumnDef column,
        CancellationToken cancellationToken
    );

    /// <summary>Whether the table has any policy in the database, whoever made it.</summary>
    /// <param name="table">A table of the replayed state.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    ValueTask<bool> HasPolicyAsync(PhysicalTable table, CancellationToken cancellationToken);

    /// <summary>What the database has of the policies of a table, which its entity declares.</summary>
    /// <param name="table">A table of the replayed state, whose entity has a policy.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    ValueTask<PolicyFindings> PoliciesOfAsync(
        PhysicalTable table,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// What keeps the table of an external entity (049), or an external view (099), from being the one that is declared:
    /// the table, a column, the type of one, or the default that fills it. Columns that are not declared are not looked at.
    /// </summary>
    /// <param name="external">What is asked of it.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    ValueTask<IReadOnlyList<string>> DifferencesOfExternalAsync(
        AskedExternal external,
        CancellationToken cancellationToken
    );
}
