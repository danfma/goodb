using System.Collections.Generic;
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
    /// Joins <paramref name="target"/> as <paramref name="alias"/> to the row of its owner, on every column of the
    /// reference. With <paramref name="mayBeAbsent"/>, when this reference or one above it is optional, an inner join
    /// would drop the row.
    /// </summary>
    public static SqlJoin Create(
        IReadOnlyList<ReferenceColumn> columns,
        string ownerAlias,
        string alias,
        EntityModel target,
        string schema,
        bool mayBeAbsent,
        NamingConvention convention
    ) =>
        new(
            new TableSource(EntityTables.Of(target, schema, convention), alias),
            mayBeAbsent ? JoinKind.Left : JoinKind.Inner,
            Condition(columns, ownerAlias, alias)
        );

    /// <summary>What ties the target, under <paramref name="alias"/>, to the row of its owner.</summary>
    public static SqlExpr Condition(
        IReadOnlyList<ReferenceColumn> columns,
        string ownerAlias,
        string alias
    ) =>
        KeyMatch.Equal(
            columns.Select(x =>
                (
                    (SqlExpr)new ColumnExpr(ownerAlias, x.Column, x.Stored),
                    (SqlExpr)new ColumnExpr(alias, x.Referenced, x.Stored),
                    x.Stored.Value
                )
            )
        );
}
