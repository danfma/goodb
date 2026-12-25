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
    /// <summary>The values an insert writes for the members that <paramref name="command"/> leaves out.</summary>
    public static IEnumerable<SqlAssignment> OfInsert(
        CommandModel command,
        EntityModel entity,
        NamingConvention convention
    ) =>
        from member in entity.Properties
        where command.Assignments.All(a => a.Column != member.Name)
        let value = ColumnDefaults.Of(member)
        where value is not null
        select new SqlAssignment(
            EntityColumns.ValueColumn(member, convention),
            new FilledValue(value)
        );

    /// <summary>Those of <paramref name="positions"/> that <paramref name="command"/> does not assign.</summary>
    public static IEnumerable<ListPosition> LeftOut(
        CommandModel command,
        IEnumerable<ListPosition> positions
    ) => positions.Where(x => command.Assignments.All(a => a.Column != x.Member));

    /// <summary>
    /// The positions an insert computes, for the members that <paramref name="command"/> leaves out (034), from the
    /// owner that <paramref name="written"/> gives the row.
    /// </summary>
    public static IEnumerable<SqlAssignment> OfPositions(
        CommandModel command,
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention,
        IReadOnlyList<SqlAssignment> written
    ) =>
        from position in LeftOut(command, entities.PositionsOf(root))
        let member = root.Model.Properties.First(x => x.Name == position.Member)
        let column = EntityColumns.ValueColumn(member, convention)
        select new SqlAssignment(
            column,
            new NextPositionValue(
                EntityTables.Of(root.Model, root.DefaultSchema, convention),
                column,
                OfOwner(position.Owner, root, entities, convention, written),
                position.Start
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
        var type = GoodbType.From(entities.Target(root, reference)!.KeyType);
        var name = EntityColumns.ForeignKeyColumn(reference, convention);
        var column = new ColumnExpr(Alias: null, name, type);

        if (written.FirstOrDefault(x => x.Column == name) is not { } assigned)
        {
            return new IsNullExpr(column, Negated: false);
        }

        var value = Expression(assigned.Value, type);
        var same = new ComparisonExpr(column, ComparisonOperator.Equal, value, type);

        if (reference.IsRequired)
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
            // 'std::now()', the one function of the language, for a key that is a DateTime.
            NativeValue { Func: "now" } => new GroupExpr(new NowExpr()),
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
