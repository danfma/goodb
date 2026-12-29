using Goodb.Migrations.Translation;

namespace Goodb.Migrations.Applying;

/// <summary>What a database has of a table that a baseline records as made.</summary>
/// <param name="Missing">The table, or its columns, that are not there.</param>
/// <param name="Notes">What is not there, or is still there, and does not stop a baseline.</param>
internal sealed record TableFindings(IReadOnlyList<string> Missing, IReadOnlyList<string> Notes);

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

    /// <summary>What the database has of the policies of a table, which its entity declares.</summary>
    /// <param name="table">A table of the replayed state, whose entity has a policy.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    ValueTask<PolicyFindings> PoliciesOfAsync(
        PhysicalTable table,
        CancellationToken cancellationToken
    );

    /// <summary>What the database has of the foreign key delete rules of a table (084).</summary>
    /// <param name="table">A table of the replayed state, which has foreign keys.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    ValueTask<ForeignKeyFindings> ForeignKeysOfAsync(
        PhysicalTable table,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// What keeps the table of an external entity from being the one that is declared (049): the table, a column, the
    /// type of one, or the default that fills it. Columns that are not declared are not looked at.
    /// </summary>
    /// <param name="table">The table as the entity declares it.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    ValueTask<IReadOnlyList<string>> DifferencesOfExternalAsync(
        PhysicalTable table,
        CancellationToken cancellationToken
    );
}
