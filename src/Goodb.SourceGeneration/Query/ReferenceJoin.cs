using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>Joins the target of a to-one reference.</summary>
internal static class ReferenceJoin
{
    /// <summary>
    /// Joins <paramref name="target"/> as <paramref name="alias"/> to the row of its owner. With
    /// <paramref name="mayBeAbsent"/>, when this reference or one above it is optional, an inner join would drop the row.
    /// </summary>
    public static SqlJoin Create(
        ReferenceModel reference,
        string ownerAlias,
        string alias,
        EntityModel target,
        string schema,
        bool mayBeAbsent,
        NamingConvention convention
    )
    {
        // ShapeValidator and NavigationPath refuse a join without it.
        var key = EntityColumns.SingleKey(target)!;

        return new SqlJoin(
            new TableSource(EntityTables.Of(target, schema, convention), alias),
            mayBeAbsent ? JoinKind.Left : JoinKind.Inner,
            new ComparisonExpr(
                new ColumnExpr(
                    ownerAlias,
                    EntityColumns.ForeignKeyColumn(reference, convention),
                    GoodbType.From(key.DslType)
                ),
                ComparisonOperator.Equal,
                new ColumnExpr(
                    alias,
                    EntityColumns.ValueColumn(key, convention),
                    GoodbType.From(key.DslType)
                ),
                GoodbType.From(key.DslType)
            )
        );
    }
}
