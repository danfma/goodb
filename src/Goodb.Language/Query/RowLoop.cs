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
    /// <summary>The columns that tell its rows apart, where the inner query stands.</summary>
    public EquatableArray<ColumnExpr> Key => stages.KeyOfTheRows(RowKey.Of(source, alias, context));

    /// <inheritdoc cref="QueryStages.Behind"/>
    public IEnumerable<string>? Behind(string rows) => stages.Behind(rows);

    /// <summary>Whether a row of the loop has the alias.</summary>
    public bool Has(string rows) => rows == alias || stages.Has(rows);
}
