using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>The rows that a query reads one by one, which an inner query is computed again for (103).</summary>
/// <param name="stages">The stages of the query.</param>
/// <param name="alias">The alias of the row of its source.</param>
/// <param name="source">What that row is of.</param>
/// <param name="context">The query of the unit.</param>
internal sealed class RowLoop(
    QueryStages stages,
    string alias,
    CatalogEntity source,
    PlanningContext context
)
{
    /// <summary>
    /// What computes a value once for each of its rows, for an inner query that has a <c>let</c> before its <c>from</c> (107);
    /// null where the clause that is read has no place for one.
    /// </summary>
    public ComputedValues? Values { get; set; }

    /// <summary>The columns that tell its rows apart, where the inner query stands.</summary>
    public EquatableArray<ColumnExpr> Key => stages.KeyOfTheRows(RowKey.Of(source, alias, context));

    /// <summary>Whether the alias is that of its row, or of what is joined or computed for it.</summary>
    public bool Has(string rows) => rows == alias || stages.Has(rows);

    /// <inheritdoc cref="QueryStages.Behind"/>
    public IEnumerable<string>? Behind(string rows) => stages.Behind(rows);
}
