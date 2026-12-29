using Goodb.SourceGeneration.Ir;

namespace Goodb.Migrations.Applying;

/// <summary>Looks in a database for the indexes of a replayed schema (063).</summary>
internal interface IIndexLookup
{
    /// <summary>What keeps the database from having the index as it is declared.</summary>
    /// <param name="table">The table of the index.</param>
    /// <param name="index">One that this kind of database holds.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <param name="compareCondition">
    /// Whether to compare the predicate of a partial index when its structure matches.
    /// </param>
    ValueTask<IndexFindings> LookForAsync(
        TableRef table,
        IndexDef index,
        CancellationToken cancellationToken,
        bool compareCondition = false
    );
}
