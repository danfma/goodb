#pragma warning disable CA1305 // SQL of a test, of names and small numbers.
using System.Text;
using Goodb.Migrations.Translation;
using Goodb.Migrations.Translation.Sqlite;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Providers.ConformanceTests.Chains;

/// <summary>
/// What a person writes for SQLite. Its <c>declare</c> takes every table of the state before to the one of the state
/// after it: the rows go to a table without rules, under their row ids, are repaired there, and then go to the table
/// as it is declared. Each cell that cannot keep its value is noted in <c>zz_exempt</c>.
/// </summary>
internal sealed class SqliteChainWriter : IChainWriter
{
    private static readonly SqliteRenderer Renderer = SqliteRenderer.Instance;

    public static SqliteChainWriter Instance { get; } = new();

    public string Dialect => "sqlite";

    public string FirstFilled(string type) =>
        type switch
        {
            "String" => "\"f1\"",
            "Char" => "\"a\"",
            "Uuid" => "\"00000000-0000-0000-0000-000000000001\"",
            _ => "1",
        };

    public string Declaration(IReadOnlyList<ReplayStep> steps, NamingConvention convention)
    {
        var unit = ReplayUnit.Of(steps)[0];
        var before = PhysicalLowering.TablesOf(unit.Before, [], convention, earlier: []);
        var after = PhysicalLowering.TablesOf(unit.After, [], convention, earlier: []);
        var origins = MemberOrigins.Of(unit);
        var sql = new StringBuilder("SELECT 1;\n");

        foreach (var table in before)
        {
            sql.AppendLine($"ALTER TABLE {Name(table)} RENAME TO zz_old{table.Id};");
        }

        foreach (var table in after)
        {
            Stage(sql, table, before.FirstOrDefault(x => x.Id == table.Id), origins);
        }

        foreach (var table in before)
        {
            sql.AppendLine($"DROP TABLE zz_old{table.Id};");
        }

        // The keys first, which the references are pointed at.
        foreach (var table in after)
        {
            RepairValues(sql, table);
        }

        foreach (var table in after)
        {
            RepairReferences(
                sql,
                table,
                before.FirstOrDefault(x => x.Id == table.Id),
                after,
                before,
                origins
            );
        }

        foreach (var table in after)
        {
            RepairRules(sql, table, after);
        }

        foreach (var table in after)
        {
            Make(sql, table);
        }

        return sql.ToString();
    }

    public string Values(IReadOnlyList<PhysicalTable> now, IReadOnlyList<PhysicalTable> final)
    {
        var sql = new StringBuilder("SELECT 1;\n");

        foreach (var table in final)
        {
            if (now.FirstOrDefault(x => x.Id == table.Id) is not { } present)
            {
                continue;
            }

            var name = Name(present);
            var filled = new List<(ColumnDef Column, bool IsUnique)>();
            var fills = new List<string>();

            foreach (
                var column in table.Columns.Where(x =>
                    x.Definition.NotNull && !x.Definition.IsGenerated
                )
            )
            {
                if (present.Column(column.Member) is not { Definition.NotNull: false } old)
                {
                    continue;
                }

                var isUnique = IsUnique(table, column.Definition.Name);

                var key = table.ForeignKeys.FirstOrDefault(x =>
                    x.Definition.Columns[0].Column == column.Definition.Name
                );

                if (key is null)
                {
                    filled.Add((old.Definition, isUnique));
                }

                fills.Add(
                    Assigned(
                        name,
                        old.Definition.Name,
                        key is null
                            ? SqliteChainValues.CandidatesOf(old.Definition.DslType.Name)
                            : $"SELECT {Renderer.Quote(key.Definition.Columns[0].Referenced)} AS v FROM "
                                + Renderer.QualifyTable(key.Definition.References),
                        isUnique
                    )
                );
            }

            // A check(a <> b) that a fill may break is taken away while the rows are filled and made different.
            var broken = present
                .Constraints.Select(x => (Check: x, Compared: ChainDeclaration.Compared(x)))
                .Where(x =>
                    x.Compared is { } compared
                    && filled.Any(y =>
                        y.Column.Name == compared.Left || y.Column.Name == compared.Right
                    )
                )
                .ToList();

            foreach (var (check, _) in broken)
            {
                sql.AppendLine($"ALTER TABLE {name} DROP CONSTRAINT {Renderer.Quote(check.Name)};");
            }

            fills.ForEach(x => sql.AppendLine(x));

            foreach (var (check, compared) in broken)
            {
                var (column, isUnique) = filled.First(x =>
                    x.Column.Name == compared!.Value.Left || x.Column.Name == compared.Value.Right
                );

                var other =
                    column.Name == compared!.Value.Right
                        ? compared.Value.Left
                        : compared.Value.Right;

                Unequal(
                    sql,
                    name,
                    other,
                    column.Name,
                    SqliteChainValues.CandidatesOf(column.DslType.Name),
                    isUnique
                );

                sql.AppendLine($"ALTER TABLE {name} ADD {Renderer.ConstraintDefinition(check)};");
            }
        }

        return sql.ToString();
    }

    private static void Stage(
        StringBuilder sql,
        PhysicalTable table,
        PhysicalTable? was,
        MemberOrigins origins
    )
    {
        var staged = $"zz_new{table.Id}";

        var columns = table.Columns.Select(x =>
            $"{Renderer.Quote(x.Definition.Name)} {Renderer.TypeName(x.Definition.DslType)}"
        );

        sql.AppendLine($"CREATE TABLE {staged} ({string.Join(", ", columns)});");

        if (was is null)
        {
            sql.AppendLine($"INSERT INTO {staged} (rowid) VALUES (1), (2);");

            return;
        }

        var sources = table.Columns.Select(x =>
        {
            var old = Origin(was, x, origins);

            if (old is null)
            {
                return "NULL";
            }

            var (from, to) = (old.Definition.DslType.Name, x.Definition.DslType.Name);

            if (TypeWidening.Allows(from, to))
            {
                return Renderer.Quote(old.Definition.Name);
            }

            sql.AppendLine($"INSERT INTO zz_exempt VALUES ({table.Id}, '{x.Member}');");

            return "NULL";
        });

        var values = string.Join(", ", sources.ToList().Prepend("rowid"));

        var targets = string.Join(
            ", ",
            table.Columns.Select(x => Renderer.Quote(x.Definition.Name)).Prepend("rowid")
        );

        sql.AppendLine($"INSERT INTO {staged} ({targets}) SELECT {values} FROM zz_old{was.Id};");
    }

    private static void RepairValues(StringBuilder sql, PhysicalTable table)
    {
        var references = table.ForeignKeys.Select(x => x.Definition.Columns[0].Column).ToHashSet();

        foreach (var column in table.Columns)
        {
            var name = column.Definition.Name;

            if (references.Contains(name))
            {
                continue;
            }

            var isUnique = IsUnique(table, name);

            if (isUnique)
            {
                Deduplicate(sql, table, column);
            }

            if (IsRequired(table, column.Definition))
            {
                if (IsRowIdKey(table, column.Definition))
                {
                    var quoted = Renderer.Quote(name);

                    sql.AppendLine(
                        $"UPDATE zz_new{table.Id} SET {quoted} = rowid WHERE {quoted} IS NULL "
                            + $"AND rowid NOT IN (SELECT {quoted} FROM zz_new{table.Id} WHERE {quoted} IS NOT NULL);"
                    );
                }

                sql.AppendLine(
                    Assigned(
                        $"zz_new{table.Id}",
                        name,
                        SqliteChainValues.CandidatesOf(column.Definition.DslType.Name),
                        isUnique
                    )
                );
            }
        }
    }

    private static void RepairReferences(
        StringBuilder sql,
        PhysicalTable table,
        PhysicalTable? was,
        IReadOnlyList<PhysicalTable> after,
        IReadOnlyList<PhysicalTable> before,
        MemberOrigins origins
    )
    {
        var staged = $"zz_new{table.Id}";

        foreach (var key in table.ForeignKeys)
        {
            var column = table.Columns.First(x =>
                x.Definition.Name == key.Definition.Columns[0].Column
            );
            var quoted = Renderer.Quote(column.Definition.Name);
            var target = $"zz_new{key.TargetId}";
            var referenced = Renderer.Quote(key.Definition.Columns[0].Referenced);
            var isUnique = IsUnique(table, column.Definition.Name);

            if (was is not null && IsRewritten(table, key, was, after, before, origins))
            {
                sql.AppendLine($"INSERT INTO zz_exempt VALUES ({table.Id}, '{key.Member}');");
            }

            sql.AppendLine(
                $"UPDATE {staged} SET {quoted} = NULL WHERE {quoted} IS NOT NULL AND CAST({quoted} AS TEXT) "
                    + $"NOT IN (SELECT CAST({referenced} AS TEXT) FROM {target} WHERE {referenced} IS NOT NULL);"
            );

            if (isUnique)
            {
                Deduplicate(sql, table, column);
            }

            if (IsRequired(table, column.Definition))
            {
                if (isUnique)
                {
                    sql.AppendLine(
                        Fails(
                            $"(SELECT count(DISTINCT {referenced}) FROM {target} WHERE {referenced} IS NOT NULL) "
                                + $">= (SELECT count(*) FROM {staged})"
                        )
                    );
                }

                sql.AppendLine(
                    Assigned(
                        staged,
                        column.Definition.Name,
                        $"SELECT {referenced} AS v FROM {target}",
                        isUnique
                    )
                );
            }
        }
    }

    // Constraints over several columns, and a check(a <> b), over the rows that the repairs have given their values.
    private static void RepairRules(
        StringBuilder sql,
        PhysicalTable table,
        IReadOnlyList<PhysicalTable> after
    )
    {
        var staged = $"zz_new{table.Id}";

        foreach (var check in table.Constraints)
        {
            if (ChainDeclaration.Compared(check) is not { } compared)
            {
                continue;
            }

            var left = table.Columns.First(x => x.Definition.Name == compared.Left);
            var right = table.Columns.First(x => x.Definition.Name == compared.Right);
            var violating = $"\"{compared.Left}\" = \"{compared.Right}\"";

            var changed =
                !IsRequired(table, right.Definition) ? right
                : !IsRequired(table, left.Definition) ? left
                : right;

            sql.AppendLine(
                $"INSERT INTO zz_exempt SELECT {table.Id}, '{changed.Member}' WHERE EXISTS "
                    + $"(SELECT 1 FROM {staged} WHERE {violating});"
            );

            if (!IsRequired(table, changed.Definition))
            {
                sql.AppendLine(
                    $"UPDATE {staged} SET \"{changed.Definition.Name}\" = NULL WHERE {violating};"
                );

                continue;
            }

            var key = table.ForeignKeys.FirstOrDefault(x =>
                x.Definition.Columns[0].Column == changed.Definition.Name
            );

            Unequal(
                sql,
                staged,
                compared.Left,
                compared.Right,
                key is null
                    ? SqliteChainValues.CandidatesOf(changed.Definition.DslType.Name)
                    : $"SELECT \"{key.Definition.Columns[0].Referenced}\" AS v FROM zz_new{key.TargetId}",
                IsUnique(table, changed.Definition.Name)
            );
        }

        foreach (var unique in table.Constraints.Where(x => IsKey(x) && x.Columns.Count > 1))
        {
            var columns = string.Join(", ", unique.Columns.Select(Renderer.Quote));

            var present = string.Join(
                " AND ",
                unique.Columns.Select(x => $"{Renderer.Quote(x)} IS NOT NULL")
            );

            var repeated =
                $"SELECT 1 FROM {staged} WHERE {present} GROUP BY {columns} HAVING count(*) > 1";

            var optional = unique
                .Columns.Select(x => table.Columns.First(y => y.Definition.Name == x))
                .FirstOrDefault(x => !IsRequired(table, x.Definition));

            if (optional is null)
            {
                sql.AppendLine(Fails($"NOT EXISTS ({repeated})"));

                continue;
            }

            var quoted = Renderer.Quote(optional.Definition.Name);

            sql.AppendLine(
                $"INSERT INTO zz_exempt SELECT {table.Id}, '{optional.Member}' WHERE EXISTS ({repeated});"
            );

            sql.AppendLine($"UPDATE {staged} SET {quoted} = NULL WHERE EXISTS ({repeated});");
        }
    }

    private static void Make(StringBuilder sql, PhysicalTable table)
    {
        var statement = SqliteShape.Of(table).Statement;

        var columns = string.Join(
            ", ",
            table.Columns.Select(x => Renderer.Quote(x.Definition.Name))
        );

        // Where the key is the number of the row, it is copied as the column alone.
        var isNumber = table.Columns.Any(x => IsRowIdKey(table, x.Definition));

        var copied = isNumber ? columns : "rowid, " + columns;

        sql.AppendLine($"CREATE TABLE {Name(table)} ({Renderer.TableElements(statement)});");

        sql.AppendLine(
            $"INSERT INTO {Name(table)} ({copied}) SELECT {copied} FROM zz_new{table.Id};"
        );

        sql.AppendLine($"DROP TABLE zz_new{table.Id};");
    }

    private static bool IsRewritten(
        PhysicalTable table,
        PhysicalForeignKey key,
        PhysicalTable was,
        IReadOnlyList<PhysicalTable> after,
        IReadOnlyList<PhysicalTable> before,
        MemberOrigins origins
    )
    {
        var old = was.ForeignKeys.FirstOrDefault(x =>
            x.Member == origins.Before(new(table.Id, key.Member))
        );

        if (
            old is null
            || old.TargetId != key.TargetId
            || origins.Before(new(key.TargetId, key.TargetMembers[0])) != old.TargetMembers[0]
        )
        {
            return true;
        }

        var now = after.First(x => x.Id == key.TargetId).Column(key.TargetMembers[0])!;
        var target = before.First(x => x.Id == old.TargetId).Column(old.TargetMembers[0])!;

        return !TypeWidening.Allows(target.Definition.DslType.Name, now.Definition.DslType.Name);
    }

    private static PhysicalColumn? Origin(
        PhysicalTable was,
        PhysicalColumn now,
        MemberOrigins origins
    ) => origins.Before(new(was.Id, now.Member)) is { } member ? was.Column(member) : null;

    // Rows that repeat a value lose it, to be given one of their own.
    private static void Deduplicate(StringBuilder sql, PhysicalTable table, PhysicalColumn column)
    {
        var staged = $"zz_new{table.Id}";
        var quoted = Renderer.Quote(column.Definition.Name);

        sql.AppendLine(
            $"INSERT INTO zz_exempt SELECT {table.Id}, '{column.Member}' WHERE EXISTS "
                + $"(SELECT 1 FROM {staged} WHERE {quoted} IS NOT NULL GROUP BY {quoted} HAVING count(*) > 1);"
        );

        sql.AppendLine(
            $"UPDATE {staged} SET {quoted} = NULL WHERE EXISTS "
                + $"(SELECT 1 FROM {staged} o WHERE o.{quoted} = {staged}.{quoted} AND o.rowid < {staged}.rowid);"
        );
    }

    // Each row without a value gets one; with 'unique', one that no other row holds, while there is one.
    private static string Assigned(string table, string column, string candidates, bool isUnique)
    {
        var quoted = Renderer.Quote(column);

        var free = isUnique
            ? $" WHERE v NOT IN (SELECT {quoted} FROM {table} WHERE {quoted} IS NOT NULL)"
            : string.Empty;

        var match = isUnique ? "g.n = d.n" : "g.n = (d.n - 1) % g.total + 1";

        return $"""
            UPDATE {table} SET {quoted} = p.v FROM (
                SELECT d.id, g.v FROM
                (SELECT rowid AS id, row_number() OVER (ORDER BY rowid) AS n FROM {table} WHERE {quoted} IS NULL) d
                JOIN (SELECT v, row_number() OVER (ORDER BY v) AS n, count(*) OVER () AS total FROM ({candidates}){free}) g
                ON {match}
            ) AS p WHERE {table}.rowid = p.id;
            """;
    }

    // One row at a time, for a value that is taken is not free for the next; the rows of a chain are few.
    private static void Unequal(
        StringBuilder sql,
        string table,
        string left,
        string right,
        string candidates,
        bool isUnique
    )
    {
        var free = isUnique
            ? $" AND v NOT IN (SELECT \"{right}\" FROM {table} WHERE \"{right}\" IS NOT NULL)"
            : string.Empty;

        for (var i = 0; i < 12; i++)
        {
            sql.AppendLine(
                $"UPDATE {table} SET \"{right}\" = (SELECT v FROM ({candidates}) WHERE v <> {table}.\"{left}\"{free} ORDER BY v LIMIT 1) "
                    + $"WHERE rowid = (SELECT rowid FROM {table} WHERE \"{left}\" = \"{right}\" LIMIT 1);"
            );
        }

        sql.AppendLine(Fails($"NOT EXISTS (SELECT 1 FROM {table} WHERE \"{left}\" = \"{right}\")"));
    }

    // Fails with what says that no value is left, when the condition does not hold.
    private static string Fails(string condition) =>
        $"CREATE TEMP TABLE zz_guard (ok CONSTRAINT \"{ChainDeclaration.NoValuesLeft}\" CHECK (ok)); "
        + $"INSERT INTO zz_guard SELECT {condition}; DROP TABLE temp.zz_guard;";

    private static bool IsRowIdKey(PhysicalTable table, ColumnDef column) =>
        column.PrimaryKey
        && table.Columns.Count(x => x.Definition.PrimaryKey) == 1
        && Renderer.TypeName(column.DslType) == "INTEGER";

    private static bool IsKey(ConstraintDef constraint) =>
        constraint.Kind is ConstraintIrKind.PrimaryKey or ConstraintIrKind.Unique;

    private static bool IsUnique(PhysicalTable table, string column) =>
        table.Constraints.Any(x => IsKey(x) && x.Columns is [var only] && only == column)
        || table.Columns.Any(x => x.Definition.Name == column && x.Definition.PrimaryKey);

    private static bool IsRequired(PhysicalTable table, ColumnDef column) =>
        column.NotNull
        || column.PrimaryKey
        || table.Constraints.Any(x =>
            x.Kind == ConstraintIrKind.PrimaryKey && x.Columns.Contains(column.Name)
        );

    private static string Name(PhysicalTable table) => Renderer.QualifyTable(table.Declared.Table);
}
