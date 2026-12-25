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
