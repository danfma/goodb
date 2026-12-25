using System.Linq;
using Goodb.SourceGeneration.Emit;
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
        // ShapeValidator and QueryEmitter refuse a join without it.
        var key = EntityColumns.SingleKey(target)!;
        var table = NamingConventions.Resolve(target.Name, target.NameOverride, convention);

        return new SqlJoin(
            new FromItem(new TableRef(schema, table), alias),
            mayBeAbsent ? JoinKind.Left : JoinKind.Inner,
            new BinaryExpr(
                new ColumnExpr(
                    ownerAlias,
                    EntityColumns.ForeignKeyColumn(reference, convention),
                    key.DslType
                ),
                "=",
                new ColumnExpr(
                    alias,
                    NamingConventions.Resolve(key.Name, key.NameOverride, convention),
                    key.DslType
                )
            )
        );
    }
}
