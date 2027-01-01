using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>A column that a table has on both sides of a step, which may give it another type.</summary>
/// <param name="Was">The table that the step finds.</param>
/// <param name="Table">The one that it leaves.</param>
/// <param name="Pair">The column in each.</param>
internal sealed record RetypedColumn(PhysicalTable Was, PhysicalTable Table, ColumnPair Pair)
{
    /// <summary>Whether the type is another one in that database.</summary>
    public bool IsAnotherIn(ISqlDialectRenderer renderer)
    {
        var (before, after) = (Pair.Before.Definition, Pair.After.Definition);

        return renderer.ColumnTypeName(before) != renderer.ColumnTypeName(after)
            || renderer is SqliteRenderer && HasAnotherSizeCheck();
    }

    /// <summary>It in that database, as <c>postgres: "app"."visit"."room_code" varchar(8)</c>.</summary>
    /// <remarks>
    /// The names are written as SQL writes them, and the one that a column still has beside the one that it gets.
    /// </remarks>
    public string LineFor(ISqlDialectRenderer renderer)
    {
        var (before, after) = (Pair.Before.Definition.Name, Pair.After.Definition.Name);
        var was = before == after ? string.Empty : $" (was {renderer.Quote(before)})";

        return $"{renderer.Database.Value}: {renderer.QualifyTable(Table.Table)}.{renderer.Quote(after)} {TypeFor(renderer)}{was}";
    }

    /// <summary>
    /// It as a later table has it, which may give it another name: the type that it had, and the column that it is. Null
    /// where it has gone.
    /// </summary>
    /// <param name="tables">The later tables.</param>
    /// <param name="origins">What the members are of which the columns of <see cref="Table"/> were.</param>
    public RetypedColumn? In(IReadOnlyList<PhysicalTable> tables, MemberOrigins origins) =>
        tables.FirstOrDefault(x => x.Id == Table.Id) is { } later
        && PairsOf(Table, later, origins).FirstOrDefault(x => x.Before == Pair.After) is { } pair
            ? this with
            {
                Table = later,
                Pair = new ColumnPair(Pair.Before, pair.After),
            }
            : null;

    /// <summary>The columns to which the step gives another type in a database of the project.</summary>
    /// <param name="migration">The steps of the migration, in order.</param>
    /// <param name="at">The place of the step among them.</param>
    /// <param name="convention">The naming convention of the project.</param>
    /// <param name="target">The databases that the project says its schema runs on (077).</param>
    public static IReadOnlyList<RetypedColumn> AtStep(
        IReadOnlyList<ReplayStep> migration,
        int at,
        NamingConvention convention,
        TargetDatabase target
    )
    {
        var (before, after) = TablesAroundStep.Of(migration, at, convention);
        var origins = MemberOrigins.Of(new ReplayUnit(migration[at]));

        return
        [
            .. from table in after
            join was in before on table.Id equals was.Id
            from pair in PairsOf(was, table, origins)
            let column = new RetypedColumn(was, table, pair)
            where DialectRenderers.Of(target).Any(column.IsAnotherIn)
            select column,
        ];
    }

    // A reference that goes between a key of one column and of several has no pair by the part that it holds, though a
    // column of it may keep its name and take another type.
    private static IEnumerable<ColumnPair> PairsOf(
        PhysicalTable was,
        PhysicalTable table,
        MemberOrigins origins
    )
    {
        var pairs = ColumnPair.Of(was, table, origins);

        var named =
            from after in table.Columns
            where pairs.All(x => x.After != after)
            from before in was.Columns
            where
                before.Definition.Name == after.Definition.Name
                && before.Member == origins.Before(new(table.Id, after.Member))
                && pairs.All(x => x.Before != before)
            select new ColumnPair(before, after);

        return pairs.Concat(named);
    }

    // SQLite has no size, so that a CHECK of the column is part of what its type is (079).
    private bool HasAnotherSizeCheck()
    {
        var renderer = SqliteRenderer.Instance;

        var checkBefore = SizeCheckOf(Was, Pair.Before)
            ?.Replace(
                renderer.Quote(Pair.Before.Definition.Name),
                renderer.Quote(Pair.After.Definition.Name)
            );

        return checkBefore != SizeCheckOf(Table, Pair.After);
    }

    private string TypeFor(ISqlDialectRenderer renderer)
    {
        var type = renderer.ColumnTypeName(Pair.After.Definition);

        return renderer is not SqliteRenderer ? type
            : SizeCheckOf(Table, Pair.After) is { } check ? $"{type} CHECK ({check})"
            : $"{type}, with no CHECK of a size";
    }

    private static string? SizeCheckOf(PhysicalTable table, PhysicalColumn column) =>
        table.Constraints.FirstOrDefault(x =>
            x.IsOfSize && x.Columns.Contains(column.Definition.Name)
        )
            is { } check
            ? SqliteRenderer.Instance.CheckCondition(check)
            : null;
}
