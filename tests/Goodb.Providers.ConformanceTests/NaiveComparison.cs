using Goodb.Migrations.Changes;
using Goodb.Migrations.Changes.PostgreSql;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// The changes that take one table to another, members being the same by their names. It knows nothing of what a
/// migration says, which the replay is for.
/// </summary>
internal static class NaiveComparison
{
    public static IReadOnlyList<DatabaseChange> Changes(
        CreateTableStatement before,
        CreateTableStatement after,
        Func<string, string> fill
    )
    {
        var table = after.Table;
        var old = before.Columns.ToDictionary(x => x.Member!);
        var now = after.Columns.ToDictionary(x => x.Member!);

        var renamed = old
            .Keys.Where(x => now.ContainsKey(x) && now[x].Name != old[x].Name)
            .ToDictionary(x => old[x].Name, x => now[x].Name);

        string Renamed(string column) => renamed.GetValueOrDefault(column, column);

        var changes = new List<DatabaseChange>();

        if (before.Table.Name != table.Name)
        {
            changes.Add(new RenameTable(before.Table, table.Name));
        }

        var stays = (after.ForeignKeys ?? []).Select(x => x.Columns[0].Column).ToHashSet();

        changes.AddRange(
            (before.ForeignKeys ?? [])
                .Where(x => !stays.Contains(Renamed(x.Columns[0].Column)))
                .Select(x => new DropForeignKey(table, x))
        );

        var wanted = FoldedConstraints.KeptByPostgreSql(after).Select(x => Says(x, [])).ToList();
        var had = FoldedConstraints.KeptByPostgreSql(before).Select(x => Says(x, renamed)).ToList();

        changes.AddRange(
            FoldedConstraints
                .KeptByPostgreSql(before)
                .Where(x =>
                    x.Kind != ConstraintIrKind.PrimaryKey && !wanted.Contains(Says(x, renamed))
                )
                .Select(x => new DropConstraint(table, x))
        );

        changes.AddRange(renamed.Select(x => new RenameColumn(table, x.Key, x.Value)));
        changes.AddRange(DerivedNames.Between([new RenamedTable(before, after, renamed)]));

        changes.AddRange(
            old.Keys.Where(x => !now.ContainsKey(x)).Select(x => new DropColumn(table, old[x].Name))
        );

        foreach (var (member, column) in now)
        {
            if (!old.TryGetValue(member, out var was))
            {
                var filled = column.NotNull && column.Default is null ? fill(member) : null;
                changes.Add(new AddColumn(table, column, ColumnLiteral.OrNone(filled)));
                continue;
            }

            if (was.DslType != column.DslType)
            {
                changes.Add(new ChangeColumnType(table, column.Name, was.DslType, column.DslType));
            }

            if (was.Default != column.Default)
            {
                changes.Add(
                    new ChangeColumnDefault(
                        table,
                        column.Name,
                        ColumnLiteral.OrNone(was.Default),
                        ColumnLiteral.OrNone(column.Default)
                    )
                );
            }

            if (column.NotNull && !was.NotNull)
            {
                changes.Add(
                    new RequireColumn(table, column.Name, ColumnLiteral.OrNone(fill(member)))
                );
            }
            else if (!column.NotNull && was.NotNull)
            {
                changes.Add(new MakeColumnOptional(table, column.Name));
            }
        }

        changes.AddRange(
            FoldedConstraints
                .KeptByPostgreSql(after)
                .Where(x => x.Kind != ConstraintIrKind.PrimaryKey && !had.Contains(Says(x, [])))
                .Select(x => new AddConstraint(table, x))
        );

        var there = (before.ForeignKeys ?? [])
            .Select(x => Renamed(x.Columns[0].Column))
            .ToHashSet();

        changes.AddRange(
            (after.ForeignKeys ?? [])
                .Where(x => !there.Contains(x.Columns[0].Column))
                .Select(x => new AddForeignKey(table, x))
        );

        return changes;
    }

    private static string Says(ConstraintDef constraint, Dictionary<string, string> renamed)
    {
        var condition = constraint.Condition is null
            ? ""
            : PostgreSqlRenderer.Instance.CheckCondition(constraint);

        var columns = constraint.Columns.Select(x => renamed.GetValueOrDefault(x, x));

        foreach (var (from, to) in renamed)
        {
            condition = condition.Replace($"\"{from}\"", $"\"{to}\"", StringComparison.Ordinal);
        }

        return $"{constraint.Kind}|{string.Join(',', columns)}|{condition}";
    }
}
