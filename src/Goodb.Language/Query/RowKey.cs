using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>The columns that tell the rows of a source apart (103).</summary>
internal static class RowKey
{
    /// <summary>
    /// Those of the primary key. Rows with none, as those of a view or of several queries, are told apart by all that they
    /// have.
    /// </summary>
    /// <param name="rows">What the rows are of.</param>
    /// <param name="alias">Their alias.</param>
    /// <param name="context">The query.</param>
    public static IEnumerable<ColumnExpr> Of(
        CatalogEntity rows,
        string alias,
        PlanningContext context
    )
    {
        var key = context.Entities.KeyOf(rows, context.Convention).Columns;

        return key.Count > 0
            ? key.Select(x => new ColumnExpr(alias, x.Column, x.Stored))
            : ValuesOf(rows, alias, context).Concat(ReferencesOf(rows, alias, context));
    }

    private static IEnumerable<ColumnExpr> ValuesOf(
        CatalogEntity rows,
        string alias,
        PlanningContext context
    ) =>
        rows
            .Model.Properties.Where(x =>
                rows.Model.PlaceOf(x.Name) is null or CollectionStorage.Column
                && !EntityColumns.IsSeveralColumns(x)
            )
            .Select(x => new ColumnExpr(
                alias,
                EntityColumns.ValueColumn(x, context.Convention),
                x.Stored
            ));

    private static IEnumerable<ColumnExpr> ReferencesOf(
        CatalogEntity rows,
        string alias,
        PlanningContext context
    ) =>
        rows
            .Model.References.SelectMany(x =>
                context.Entities.ReferenceKeyOf(rows, x, context.Convention)?.BoundParts ?? []
            )
            .Select(x => new ColumnExpr(alias, x.Column.Column, x.Column.Stored));
}
