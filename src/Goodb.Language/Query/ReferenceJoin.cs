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
            KeyMatch.Equal(
                columns.Select(x =>
                {
                    var type = GoodbType.From(x.DslType);

                    return (
                        (SqlExpr)
                            new ColumnExpr(ownerAlias, x.Column, type)
                            {
                                ColumnType = x.ColumnType,
                            },
                        (SqlExpr)
                            new ColumnExpr(alias, x.Referenced, type)
                            {
                                ColumnType = x.ColumnType,
                                IsKey = true,
                            },
                        type
                    );
                })
            )
        );
}
