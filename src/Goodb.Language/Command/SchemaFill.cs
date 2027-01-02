using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Query;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>What a statement writes without the command saying so, as the schema says (029).</summary>
internal static class SchemaFill
{
    /// <summary>
    /// The values that the schema gives the members an insert leaves out, as the table has them in its <c>DEFAULT</c>: the
    /// statement writes only those that it has to know (<see cref="LeftToTheTable"/>).
    /// </summary>
    public static IEnumerable<SqlAssignment> OfInsert(
        InsertOmissions omitted,
        NamingConvention convention
    ) =>
        from member in omitted.BySchema
        let value = ColumnDefaults.Of(member)
        where value is not null
        select new SqlAssignment(
            EntityColumns.ValueColumn(member, convention),
            new FilledValue(value) { Cast = ColumnCast.Of(member.Stored) }
        );

    /// <summary>
    /// The values of the session that an insert binds for the members that it leaves out (041). Every database gets
    /// them bound, so that none depends on the default of a column.
    /// </summary>
    public static List<SqlAssignment> OfSession(
        InsertOmissions omitted,
        CatalogEntity root,
        NamingConvention convention,
        UnitScope scope
    ) =>
        [
            .. omitted
                .BySchema.Where(x => x.Default?.Session is not null)
                .Select(x => FromSession(x, root, convention, scope))
                .OfType<SqlAssignment>(),
        ];

    // None where the value has no declaration.
    private static SqlAssignment? FromSession(
        PropertyModel member,
        CatalogEntity root,
        NamingConvention convention,
        UnitScope scope
    ) =>
        scope.SessionDefault(
            member.Default!.Session!.Value.Of(root.Module),
            DecimalLimit.Of($"{root.Model.Name}.{member.Name}", member.Stored, member.Size)
        )
            is { } value
            ? new SqlAssignment(
                EntityColumns.ValueColumn(member, convention),
                value with
                {
                    Cast = ColumnCast.Of(member.Stored),
                }
            )
            : null;

    /// <summary>
    /// The calls of the functions of the database that the schema gives the members an insert leaves out (066). The table
    /// makes them, but for those that the statement has to know (<see cref="LeftToTheTable"/>).
    /// </summary>
    public static List<SqlAssignment> OfCalls(
        InsertOmissions omitted,
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention,
        UnitScope scope
    ) =>
        [
            .. omitted
                .BySchema.Where(x => x.Default?.Call is not null)
                .Select(x => Called(x, root, entities, convention, scope))
                .OfType<SqlAssignment>(),
        ];

    // None where the declaration is broken: the unit is then left out, and what is wrong is said of the schema.
    private static SqlAssignment? Called(
        PropertyModel member,
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention,
        UnitScope scope
    )
    {
        var written = member.Default!.Call!;

        var declared = new DeclaredFunctions(root.Module, entities.DefaultFunctions);

        if (declared.CallOf(member) is not { } call)
        {
            scope.Unit.Called.AddRefused();

            return null;
        }

        // A unit that would call a function which its database has no name for throws there.
        scope.Unit.Called.Add(call.Function, written.Written, member.Name);

        return new SqlAssignment(
            EntityColumns.ValueColumn(member, convention),
            new ComputedValue(call) { Cast = ColumnCast.Of(member.Stored) }
        );
    }

    /// <summary>
    /// The positions an insert computes, for the members that it leaves out (034), from the owner that
    /// <paramref name="written"/> gives the row.
    /// </summary>
    public static IEnumerable<SqlAssignment> OfPositions(
        InsertOmissions omitted,
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention,
        IReadOnlyList<SqlAssignment> written,
        bool isFromList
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
            {
                PartitionedBy = isFromList
                    ? OwnerGiven(positioned.Position.Owner, root, entities, convention, written)
                    : null,
            }
        );

    // What the insert gives the columns of the owner, which tells the items of one owner from those of another.
    private static EquatableArray<SqlExpr> OwnerGiven(
        ReferenceModel reference,
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention,
        IReadOnlyList<SqlAssignment> written
    ) =>
        new([
            .. from column in entities.ColumnsOf(root, reference, convention)
            from assignment in written
            where assignment.Column == column.Column
            select Expression(assignment.Value, GoodbType.From(column.DslType)),
        ]);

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

        // Without the reference, a shared column says nothing of which owner the row has: there is none.
        if (!reference.IsRequired && columns.Any(x => x.IsShared))
        {
            return OfSharingOwner(columns, written);
        }

        return All(
            columns,
            part => Grouped(Of(part, reference.IsRequired, written), columns.Count)
        );
    }

    // The rows of the owner that is given, or those without one where the reference is given none.
    private static SqlExpr OfSharingOwner(
        IReadOnlyList<ReferenceColumn> columns,
        IReadOnlyList<SqlAssignment> written
    )
    {
        var own = columns.Own();

        var absent = All(own, part => new IsNullExpr(ColumnOf(part), Negated: false));

        // Nothing is given to an insert that leaves the reference out.
        if (own.Any(x => written.All(y => y.Column != x.Column)))
        {
            return absent;
        }

        var present = All(columns, part => Of(part, isRequired: true, written));

        var none = All(
            own,
            part => new LogicalExpr(
                LogicalOperator.And,
                new IsNullExpr(ColumnOf(part), Negated: false),
                new IsNullExpr(
                    Expression(
                        written.First(y => y.Column == part.Column).Value,
                        GoodbType.From(part.DslType)
                    ),
                    Negated: false
                )
            )
        );

        return new GroupExpr(
            new LogicalExpr(LogicalOperator.Or, new GroupExpr(present), new GroupExpr(none))
        );
    }

    private static ColumnExpr ColumnOf(ReferenceColumn part) =>
        new(Alias: null, part.Column, part.Stored);

    private static SqlExpr Of(
        ReferenceColumn part,
        bool isRequired,
        IReadOnlyList<SqlAssignment> written
    ) => OfColumn(ColumnOf(part), GoodbType.From(part.DslType), isRequired, written);

    private static SqlExpr All(
        IReadOnlyList<ReferenceColumn> columns,
        System.Func<ReferenceColumn, SqlExpr> condition
    ) =>
        columns
            .Select(condition)
            .Aggregate((all, next) => new LogicalExpr(LogicalOperator.And, all, next));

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

    /// <summary>
    /// What an assignment writes, to be compared: the same placeholder, so nothing is bound again.
    /// </summary>
    public static SqlExpr Expression(SqlValue value, GoodbType type) =>
        value switch
        {
            ParamValue x => new ParamExpr(x.Index, type),
            ComputedValue x => new GroupExpr(x.Expr),
            // A shared member that the schema fills.
            FilledValue x => new FilledExpr(x.Literal),
            NextPositionValue x => new NextPositionExpr(x),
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
            new ColumnExpr(rowAlias, column, member.Stored),
            ArithmeticOperator.Add,
            new OneExpr(type),
            type
        );

        // As '+=' does, so that PostgreSQL does not hold a Byte that no byte can read.
        SqlExpr stored = type == GoodbType.Byte ? new ByteRangeExpr(sum) : sum;

        return new SqlAssignment(column, new ComputedValue(stored));
    }
}
