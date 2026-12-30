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
    /// <returns>A line for each column and database, as <c>postgres: app.visit.room_code varchar(8)</c>.</returns>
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
        var later = ofPlan.Skip(at + 1).Select(x => x.After).ToList();

        var before = PhysicalLowering.TablesOf(
            declare.Before,
            [declare.After, .. later],
            convention
        );

        var after = PhysicalLowering.TablesOf(declare.After, later, convention);
        var origins = MemberOrigins.Of(new ReplayUnit(declare));

        var columns = after
            .SelectMany(table =>
                before
                    .Where(x => x.Id == table.Id)
                    .SelectMany(
                        was => ColumnPair.Of(was, table, origins),
                        (was, pair) => (was, table, pair)
                    )
            )
            .ToList();

        var postgreSql = columns
            .Where(x => PostgreSqlType(x.pair.Before) != PostgreSqlType(x.pair.After))
            .Select(x =>
                $"postgres: {x.table.Table.Schema}.{x.table.Table.Name}.{x.pair.After.Definition.Name} "
                + PostgreSqlType(x.pair.After)
            );

        if (target.IsPostgreSqlAlone())
        {
            return [.. postgreSql];
        }

        var sqlite = columns
            .Where(x => IsAnotherInSqlite(x.was, x.table, x.pair))
            .Select(x =>
                $"sqlite: {SqliteRenderer.TableName(x.table.Table)}.{x.pair.After.Definition.Name} "
                + SqliteType(x.table, x.pair.After)
            );

        return [.. postgreSql, .. sqlite];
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
