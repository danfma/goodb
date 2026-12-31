using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>
/// The columns that the <c>declare</c> of a planned migration gives another type, the copies among them: those of
/// references, of collection tables, and of what refers to these. Nothing but the person's SQL changes them.
/// </summary>
internal static class RetypedColumns
{
    /// <param name="steps">The replay of the migrations, the planned one last.</param>
    /// <param name="planned">The path of the planned one.</param>
    /// <param name="convention">The naming convention of the project.</param>
    /// <param name="target">The databases that the project says its schema runs on (077).</param>
    /// <returns>
    /// A line for each column and database, as <c>postgres: "app"."visit"."room_code" varchar(8)</c>.
    /// </returns>
    public static IReadOnlyList<string> Of(
        IReadOnlyList<ReplayStep> steps,
        string planned,
        NamingConvention convention,
        TargetDatabase target
    )
    {
        var ofPlan = steps.Where(x => x.File.Path == planned).ToList();
        var at = ofPlan.FindIndex(x => x.Statement is Declare);

        if (at < 0)
        {
            return [];
        }

        var declare = ofPlan[at];

        // A reference that does not fit keeps the columns that it had, so the states before are read too.
        var earlier = ofPlan.Take(at).Select(x => new ReplayUnit(x)).ToList();

        var before = PhysicalLowering.TablesOf(
            declare.Before,
            NearbyState.LeftBy(ofPlan.Skip(at)),
            convention,
            NearbyState.FoundBy(earlier)
        );

        var after = PhysicalLowering.TablesOf(
            declare.After,
            NearbyState.LeftBy(ofPlan.Skip(at + 1)),
            convention,
            NearbyState.FoundBy([.. earlier, new ReplayUnit(declare)])
        );

        var origins = MemberOrigins.Of(new ReplayUnit(declare));

        var columns = after
            .SelectMany(table =>
                before
                    .Where(x => x.Id == table.Id)
                    .SelectMany(
                        was => PairsOf(was, table, origins),
                        (was, pair) => (was, table, pair)
                    )
            )
            .ToList();

        var postgreSql = columns
            .Where(x => PostgreSqlType(x.pair.Before) != PostgreSqlType(x.pair.After))
            .Select(x =>
                Line(
                    "postgres",
                    PostgreSqlRenderer.Instance,
                    x.table.Table,
                    x.pair,
                    PostgreSqlType(x.pair.After)
                )
            );

        if (target.IsPostgreSqlAlone())
        {
            return [.. postgreSql];
        }

        var sqlite = columns
            .Where(x => IsAnotherInSqlite(x.was, x.table, x.pair))
            .Select(x =>
                Line(
                    "sqlite",
                    SqliteRenderer.Instance,
                    x.table.Table,
                    x.pair,
                    SqliteType(x.table, x.pair.After)
                )
            );

        return target.IsSqliteAlone() ? [.. sqlite] : [.. postgreSql, .. sqlite];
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

    // The names are written as SQL writes them, and the one that a column still has beside the one that it gets.
    private static string Line(
        string database,
        ISqlDialectRenderer renderer,
        TableRef table,
        ColumnPair pair,
        string type
    )
    {
        var (before, after) = (pair.Before.Definition.Name, pair.After.Definition.Name);
        var was = before == after ? string.Empty : $" (was {renderer.Quote(before)})";

        return $"{database}: {renderer.QualifyTable(table)}.{renderer.Quote(after)} {type}{was}";
    }

    private static string PostgreSqlType(PhysicalColumn column) =>
        PostgreSqlRenderer.Instance.ColumnTypeName(column.Definition);

    // SQLite has no size, so that a CHECK of the column is part of what its type is (079).
    private static bool IsAnotherInSqlite(PhysicalTable was, PhysicalTable table, ColumnPair pair)
    {
        var renderer = SqliteRenderer.Instance;
        var (before, after) = (pair.Before.Definition, pair.After.Definition);

        var checkBefore = SizeCheckOf(was, pair.Before)
            ?.Replace(renderer.Quote(before.Name), renderer.Quote(after.Name));

        return renderer.ColumnTypeName(before) != renderer.ColumnTypeName(after)
            || checkBefore != SizeCheckOf(table, pair.After);
    }

    private static string SqliteType(PhysicalTable table, PhysicalColumn column)
    {
        var type = SqliteRenderer.Instance.ColumnTypeName(column.Definition);

        return SizeCheckOf(table, column) is { } check
            ? $"{type} CHECK ({check})"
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
