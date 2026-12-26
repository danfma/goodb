using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>What a statement writes without the command saying so, as the schema says (029).</summary>
internal static class SchemaFill
{
    /// <summary>The values an insert writes for the members that it leaves to the schema.</summary>
    public static IEnumerable<SqlAssignment> OfInsert(
        InsertOmissions omitted,
        NamingConvention convention
    ) =>
        from member in omitted.BySchema
        let value = ColumnDefaults.Of(member)
        where value is not null
        select new SqlAssignment(
            EntityColumns.ValueColumn(member, convention),
            new FilledValue(value)
            {
                Cast = ColumnCast.Of(member.ColumnType, GoodbType.From(member.DslType)),
            }
        );

    /// <summary>
    /// The positions an insert computes, for the members that it leaves out (034), from the owner that
    /// <paramref name="written"/> gives the row.
    /// </summary>
    public static IEnumerable<SqlAssignment> OfPositions(
        InsertOmissions omitted,
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention,
        IReadOnlyList<SqlAssignment> written
    ) =>
        from positioned in omitted.ByPosition
        let column = EntityColumns.ValueColumn(positioned.Member, convention)
        select new SqlAssignment(
            column,
            new NextPositionValue(
                EntityTables.Of(root.Model, root.DefaultSchema, convention),
                column,
                OfOwner(positioned.Position.Owner, root, entities, convention, written),
                positioned.Position.Start
            )
        );

    // The rows of the owner the insert gives the row; those without one where it gives none, and where the value it
    // gives an optional reference turns out to be NULL.
    private static SqlExpr OfOwner(
        ReferenceModel reference,
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention,
        IReadOnlyList<SqlAssignment> written
    )
    {
        var columns = entities.ColumnsOf(root, reference, convention);

        return columns
            .Select(part =>
            {
                var type = GoodbType.From(part.DslType);
                var column = new ColumnExpr(Alias: null, part.Column, type)
                {
                    ColumnType = part.ColumnType,
                };

                return Grouped(
                    OfColumn(column, type, reference.IsRequired, written),
                    columns.Count
                );
            })
            .Aggregate((all, next) => new LogicalExpr(LogicalOperator.And, all, next));
    }

    // A condition of one column is written as it is; several that are joined keep their parentheses.
    private static SqlExpr Grouped(SqlExpr condition, int columns) =>
        columns > 1 && condition is LogicalExpr { Operator: LogicalOperator.Or }
            ? new GroupExpr(condition)
            : condition;

    private static SqlExpr OfColumn(
        ColumnExpr column,
        GoodbType type,
        bool isRequired,
        IReadOnlyList<SqlAssignment> written
    )
    {
        if (written.FirstOrDefault(x => x.Column == column.Column) is not { } assigned)
        {
            return new IsNullExpr(column, Negated: false);
        }

        var value = Expression(assigned.Value, type);
        var same = new ComparisonExpr(column, ComparisonOperator.Equal, value, type);

        if (isRequired)
        {
            return same;
        }

        var bothNull = new LogicalExpr(
            LogicalOperator.And,
            new IsNullExpr(column, Negated: false),
            new IsNullExpr(value, Negated: false)
        );

        return new LogicalExpr(LogicalOperator.Or, same, new GroupExpr(bothNull));
    }

    // What an assignment to a reference writes, to be compared: the same placeholder, so nothing is bound again.
    private static SqlExpr Expression(SqlValue value, GoodbType type) =>
        value switch
        {
            ParamValue x => new ParamExpr(x.Index, type),
            ComputedValue x => new GroupExpr(x.Expr),
            _ => throw new System.NotSupportedException(
                $"A reference cannot be written with {value.GetType().Name}."
            ),
        };

    /// <summary>
    /// What every update of a row does besides what it assigns: each version of the stored row goes up by one.
    /// <paramref name="rowAlias"/> names that row where a column alone could be another's.
    /// </summary>
    public static IEnumerable<SqlAssignment> OfUpdate(
        EntityModel entity,
        NamingConvention convention,
        string? rowAlias
    ) => Versions(entity).Select(x => Incremented(x, convention, rowAlias));

    private static IEnumerable<PropertyModel> Versions(EntityModel entity) =>
        entity.Properties.Where(x => x.Fill == MemberFill.Version);

    private static SqlAssignment Incremented(
        PropertyModel member,
        NamingConvention convention,
        string? rowAlias
    )
    {
        var column = EntityColumns.ValueColumn(member, convention);
        var type = GoodbType.From(member.DslType);

        var sum = new ArithmeticExpr(
            new ColumnExpr(rowAlias, column, type),
            ArithmeticOperator.Add,
            new OneExpr(type),
            type
        );

        // As '+=' does, so that PostgreSQL does not hold a Byte that no byte can read.
        SqlExpr stored = type == GoodbType.Byte ? new ByteRangeExpr(sum) : sum;

        return new SqlAssignment(column, new ComputedValue(stored));
    }
}
