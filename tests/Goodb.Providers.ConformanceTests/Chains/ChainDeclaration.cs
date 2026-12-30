using System.Text;
using System.Text.RegularExpressions;
using Goodb.Migrations.Translation;
using Goodb.Migrations.Translation.PostgreSql;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Providers.ConformanceTests.Chains;

/// <summary>
/// The SQL that a person writes in the <c>run</c> of a <c>declare</c>: it takes the tables of the state before it to
/// those of the state after it, in place. A value is rewritten only where no value can stay, and each such cell is
/// noted in <c>zz.exempt</c>.
/// </summary>
internal sealed class ChainDeclaration
{
    /// <summary>What the SQL says when there are more rows than combinations of what several required members may hold.</summary>
    public const string NoValuesLeft = "the chain has no values left for these rows";

    private static readonly PostgreSqlRenderer Renderer = PostgreSqlRenderer.Instance;

    private static readonly Regex Comparison = new(
        "^\\(*\"(?<left>\\w+)\" <> \"(?<right>\\w+)\"\\)*$",
        RegexOptions.None,
        TimeSpan.FromSeconds(1)
    );

    private readonly StringBuilder _sql = new();
    private readonly IReadOnlyList<PhysicalTable> _before;
    private readonly IReadOnlyList<PhysicalTable> _after;
    private readonly MemberOrigins _origins;

    private ChainDeclaration(
        IReadOnlyList<PhysicalTable> before,
        IReadOnlyList<PhysicalTable> after,
        MemberOrigins origins
    )
    {
        _before = before;
        _after = after;
        _origins = origins;
    }

    public static string Write(IReadOnlyList<ReplayStep> steps, NamingConvention convention)
    {
        var unit = ReplayUnit.Of(steps)[0];

        var declaration = new ChainDeclaration(
            AsKept(PhysicalLowering.TablesOf(unit.Before, [], convention, earlier: [])),
            AsKept(PhysicalLowering.TablesOf(unit.After, [], convention, earlier: [])),
            MemberOrigins.Of(unit)
        );

        declaration.Unbind();
        declaration.Rearrange();
        declaration.Repair();
        declaration.Bind();

        return declaration._sql.ToString();
    }

    /// <summary>The tables with the constraints that PostgreSQL has of those they are declared with.</summary>
    public static IReadOnlyList<PhysicalTable> AsKept(IReadOnlyList<PhysicalTable> tables) =>
        [
            .. tables.Select(x =>
                x with
                {
                    Constraints = PostgreSqlTranslation.Instance.ConstraintsKept(x),
                }
            ),
        ];

    // Every key, constraint, default and requirement goes, to come back as the state after says.
    private void Unbind()
    {
        foreach (var kind in new[] { "f", "p', 'u', 'c" })
        {
            Line(
                $"""
                DO $unbind$ DECLARE k record; BEGIN
                  FOR k IN SELECT c.conname, c.conrelid::regclass AS t FROM pg_constraint c
                    JOIN pg_namespace n ON n.oid = c.connamespace
                    WHERE c.contype IN ('{kind}') AND c.conrelid <> 0 AND n.nspname NOT IN ('pg_catalog', 'information_schema', 'goodb', 'zz')
                  LOOP EXECUTE format('ALTER TABLE %s DROP CONSTRAINT %I', k.t, k.conname); END LOOP;
                END $unbind$;
                """
            );
        }

        foreach (var table in _before)
        {
            var name = Name(table);

            foreach (var column in table.Columns.Select(x => x.Definition))
            {
                var quoted = Renderer.Quote(column.Name);

                Line($"ALTER TABLE {name} ALTER COLUMN {quoted} DROP IDENTITY IF EXISTS;");
                Line($"ALTER TABLE {name} ALTER COLUMN {quoted} DROP DEFAULT;");
                Line($"ALTER TABLE {name} ALTER COLUMN {quoted} DROP NOT NULL;");
            }
        }
    }

    private void Rearrange()
    {
        foreach (var table in _before.Where(x => _after.All(y => y.Id != x.Id)))
        {
            Line($"DROP TABLE {Name(table)};");
        }

        var staying = _before.Join(_after, x => x.Id, x => x.Id, (Was, Is) => (Was, Is)).ToList();

        // Under a name of their own first, so that two may exchange theirs.
        foreach (var (was, now) in staying.Where(x => x.Was.Table != x.Is.Table))
        {
            Line($"ALTER TABLE {Name(was)} RENAME TO zz_t{was.Id};");
        }

        foreach (var schema in _after.Select(x => x.Declared.Table.Schema).Distinct())
        {
            Line(Renderer.Render(new CreateSchemaStatement(schema!)) + ";");
        }

        foreach (var (was, now) in staying.Where(x => x.Was.Table != x.Is.Table))
        {
            var moved = new TableRef(was.Table.Schema, $"zz_t{was.Id}");

            if (was.Table.Schema != now.Table.Schema)
            {
                Line(
                    $"ALTER TABLE {Renderer.QualifyTable(moved)} SET SCHEMA {Renderer.Quote(now.Table.Schema!)};"
                );
                moved = moved with { Schema = now.Table.Schema };
            }

            Line(
                $"ALTER TABLE {Renderer.QualifyTable(moved)} RENAME TO {Renderer.Quote(now.Table.Name)};"
            );
        }

        foreach (var (was, now) in staying)
        {
            RearrangeColumns(was, now);
        }

        foreach (var table in _after.Where(x => _before.All(y => y.Id != x.Id)))
        {
            var columns = table.Columns.Select(x =>
                $"{Renderer.Quote(x.Definition.Name)} {TypeOf(x.Definition)}"
            );

            Line(
                $"CREATE TABLE {Name(table)} ({string.Join(", ", columns.Append("zz_row bigint NOT NULL DEFAULT nextval('zz.row_number')"))});"
            );
        }
    }

    private void RearrangeColumns(PhysicalTable was, PhysicalTable now)
    {
        var name = Name(now);

        var matched = now.Columns.Select(x => (Is: x, Was: Origin(was, x))).ToList();

        foreach (var gone in was.Columns.Where(x => matched.All(y => y.Was != x)))
        {
            Line($"ALTER TABLE {name} DROP COLUMN {Renderer.Quote(gone.Definition.Name)};");
        }

        var renamed = matched
            .Where(x => x.Was is not null && x.Was.Definition.Name != x.Is.Definition.Name)
            .ToList();

        for (var i = 0; i < renamed.Count; i++)
        {
            Line(
                $"ALTER TABLE {name} RENAME COLUMN {Renderer.Quote(renamed[i].Was!.Definition.Name)} TO zz_c{i};"
            );
        }

        for (var i = 0; i < renamed.Count; i++)
        {
            Line(
                $"ALTER TABLE {name} RENAME COLUMN zz_c{i} TO {Renderer.Quote(renamed[i].Is.Definition.Name)};"
            );
        }

        foreach (var (column, old) in matched)
        {
            var quoted = Renderer.Quote(column.Definition.Name);
            var type = TypeOf(column.Definition);

            if (old is null)
            {
                Line($"ALTER TABLE {name} ADD COLUMN {quoted} {type};");
            }
            else if (TypeOf(old.Definition) != type)
            {
                if (
                    TypeWidening.Allows(old.Definition.DslType.Name, column.Definition.DslType.Name)
                )
                {
                    Line($"ALTER TABLE {name} ALTER COLUMN {quoted} TYPE {type};");
                }
                else
                {
                    Exempt(now, column.Definition.Name);
                    Line($"ALTER TABLE {name} ALTER COLUMN {quoted} TYPE {type} USING NULL;");
                }
            }
        }
    }

    // Rows in the new tables, values where the new state asks for one, and references that find their row.
    private void Repair()
    {
        var isAdded = _after.Where(x => _before.All(y => y.Id != x.Id)).ToList();

        foreach (var table in isAdded)
        {
            Line($"INSERT INTO {Name(table)} (zz_row) VALUES (DEFAULT), (DEFAULT);");
        }

        // The keys first, which the references are pointed at.
        foreach (var table in _after)
        {
            var references = table
                .ForeignKeys.Select(x => x.Definition.Columns[0].Column)
                .ToHashSet();

            foreach (var column in table.Columns.Select(x => x.Definition))
            {
                if (references.Contains(column.Name))
                {
                    continue;
                }

                var isUnique = IsUnique(table, column.Name);

                if (isUnique)
                {
                    Deduplicate(table, column.Name);
                }

                if (IsRequired(table, column))
                {
                    Line(ChainFill.Values(Name(table), column.Name, TypeOf(column), isUnique));
                }
            }
        }

        foreach (var table in _after)
        {
            var name = Name(table);

            foreach (var key in table.ForeignKeys)
            {
                var column = key.Definition.Columns[0].Column;
                var quoted = Renderer.Quote(column);
                var target = Renderer.QualifyTable(key.Definition.References);
                var referenced = Renderer.Quote(key.Definition.Columns[0].Referenced);

                var orphan =
                    $"{quoted} IS NOT NULL AND NOT EXISTS (SELECT 1 FROM {target} p WHERE p.{referenced}::text = t.{quoted}::text)";

                var definition = table.Columns.First(x => x.Definition.Name == column).Definition;
                var isUnique = IsUnique(table, column);

                if (IsRewritten(table, key))
                {
                    Exempt(table, column);
                }

                Line($"UPDATE {name} t SET {quoted} = NULL WHERE {orphan};");

                if (isUnique)
                {
                    Deduplicate(table, column);
                }

                if (IsRequired(table, definition))
                {
                    Line(
                        ChainFill.Reference(
                            name,
                            column,
                            target,
                            key.Definition.Columns[0].Referenced,
                            isUnique
                        )
                    );
                }
            }

            foreach (var unique in table.Constraints.Where(x => IsKey(x) && x.Columns.Count > 1))
            {
                var columns = string.Join(", ", unique.Columns.Select(Renderer.Quote));

                Line(
                    $"DO $check$ BEGIN IF EXISTS (SELECT 1 FROM {name} GROUP BY {columns} HAVING count(*) > 1 AND num_nulls({columns}) = 0) "
                        + $"THEN {ToldApart(table, unique)} END IF; END $check$;"
                );
            }

            Unequal(table);
        }
    }

    // Values that a 'check(a != b)' of the table takes, over the rows that hold one value in both; where there is none,
    // or giving one repeats a 'unique', the chain has no values left.
    private void Unequal(PhysicalTable table)
    {
        var name = Name(table);
        var checks = table.Constraints.Where(x => x.Kind == ConstraintIrKind.Check).ToList();
        var isToldApart = false;

        foreach (var check in checks)
        {
            if (Compared(check) is not { } compared)
            {
                continue;
            }

            isToldApart = true;

            var left = ColumnOf(table, compared.Left);
            var right = ColumnOf(table, compared.Right);
            var violating = $"\"{left.Name}\" = \"{right.Name}\"";

            var optional =
                !IsRequired(table, right) ? right
                : !IsRequired(table, left) ? left
                : null;

            Line(
                $"DO $unequal$ BEGIN IF EXISTS (SELECT 1 FROM {name} WHERE {violating}) THEN "
                    + Exemption(table, (optional ?? right).Name)
                    + (
                        optional is null
                            ? ChainFill.Unequal(
                                name,
                                left.Name,
                                right.Name,
                                CandidatesOf(table, right),
                                IsUnique(table, right.Name),
                                NoValuesLeft
                            )
                            : $" UPDATE {name} SET \"{optional.Name}\" = NULL WHERE {violating};"
                    )
                    + " END IF; END $unequal$;"
            );
        }

        // Only what was changed here can have repeated a 'unique'.
        if (!isToldApart)
        {
            return;
        }

        foreach (var unique in table.Constraints.Where(x => IsKey(x) && x.Columns.Count > 1))
        {
            var columns = string.Join(", ", unique.Columns.Select(Renderer.Quote));

            Line(
                $"DO $check$ BEGIN IF EXISTS (SELECT 1 FROM {name} GROUP BY {columns} HAVING count(*) > 1 AND num_nulls({columns}) = 0) "
                    + $"THEN RAISE EXCEPTION '{NoValuesLeft}'; END IF; END $check$;"
            );
        }
    }

    /// <summary>The two columns that a <c>check(a != b)</c> compares, or null for another constraint.</summary>
    public static (string Left, string Right)? Compared(ConstraintDef check) =>
        check.Kind == ConstraintIrKind.Check
        && Comparison.Match(Renderer.CheckCondition(check)) is { Success: true } unequal
            ? (unequal.Groups["left"].Value, unequal.Groups["right"].Value)
            : null;

    private static ColumnDef ColumnOf(PhysicalTable table, string name) =>
        table.Columns.First(x => x.Definition.Name == name).Definition;

    // What makes the rows of a table differ in the columns of a 'unique': one of them is left out where it may be, and
    // each row takes a combination of its own where all are required.
    private static string ToldApart(PhysicalTable table, ConstraintDef unique)
    {
        var name = Name(table);

        var columns = unique
            .Columns.Select(x => table.Columns.First(y => y.Definition.Name == x).Definition)
            .ToList();

        if (columns.FirstOrDefault(x => !IsRequired(table, x)) is { } optional)
        {
            return $"{Exemption(table, optional.Name)} UPDATE {name} SET {Renderer.Quote(optional.Name)} = NULL;";
        }

        var exempt = string.Join(" ", columns.Select(x => Exemption(table, x.Name)));

        var combinations = ChainFill.Combinations(
            name,
            [.. columns.Select(x => (x.Name, CandidatesOf(table, x)))],
            NoValuesLeft
        );

        return $"{exempt}\n{combinations}";
    }

    private static string CandidatesOf(PhysicalTable table, ColumnDef column) =>
        table.ForeignKeys.FirstOrDefault(x => x.Definition.Columns[0].Column == column.Name)
            is { } key
            ? ChainFill.CandidatesOf(
                Renderer.QualifyTable(key.Definition.References),
                key.Definition.Columns[0].Referenced
            )
            : ChainFill.CandidatesOf(TypeOf(column));

    private void Bind()
    {
        foreach (var table in _after)
        {
            var name = Name(table);

            foreach (var column in table.Columns.Select(x => x.Definition))
            {
                var quoted = Renderer.Quote(column.Name);

                if (IsRequired(table, column))
                {
                    Line($"ALTER TABLE {name} ALTER COLUMN {quoted} SET NOT NULL;");
                }

                if (column.IsGenerated)
                {
                    Line(
                        $"ALTER TABLE {name} ALTER COLUMN {quoted} ADD GENERATED ALWAYS AS IDENTITY;"
                    );
                    Line(
                        $"SELECT setval(pg_get_serial_sequence('{name.Replace("'", "''")}', '{column.Name}'), coalesce(max({quoted}), 0) + 1, false) FROM {name};"
                    );
                }

                if (column.Default is not null)
                {
                    Line(
                        $"ALTER TABLE {name} ALTER COLUMN {quoted} SET DEFAULT {Renderer.DefaultExpression(column.Default)};"
                    );
                }
            }

            foreach (var constraint in table.Constraints)
            {
                Line($"ALTER TABLE {name} ADD {Renderer.ConstraintDefinition(constraint)};");
            }
        }

        foreach (var table in _after)
        {
            foreach (var key in table.ForeignKeys)
            {
                Line(
                    $"ALTER TABLE {Name(table)} ADD {Renderer.ForeignKeyDefinition(key.Definition)};"
                );
            }
        }
    }

    // A reference that goes to another target, or to a key that is rewritten, cannot keep its values.
    private bool IsRewritten(PhysicalTable table, PhysicalForeignKey key)
    {
        var was = _before.FirstOrDefault(x => x.Id == table.Id);

        if (was is null)
        {
            return false;
        }

        var old = was.ForeignKeys.FirstOrDefault(x =>
            x.Member == _origins.Before(new(table.Id, key.Member))
        );

        return old is null
            || old.TargetId != key.TargetId
            || !key
                .TargetMembers.Select(x => _origins.Before(new(key.TargetId, x)))
                .SequenceEqual(old.TargetMembers)
            || key.TargetMembers.Any(x => IsRetyped(key.TargetId, x));
    }

    private bool IsRetyped(int id, string member)
    {
        var now = _after.First(x => x.Id == id);
        var was = _before.FirstOrDefault(x => x.Id == id);
        var column = now.Columns.First(x => x.Member == member);
        var old = was is null ? null : Origin(was, column);

        return old is null
            || (
                TypeOf(old.Definition) != TypeOf(column.Definition)
                && !TypeWidening.Allows(old.Definition.DslType.Name, column.Definition.DslType.Name)
            );
    }

    private PhysicalColumn? Origin(PhysicalTable was, PhysicalColumn now) =>
        _origins.Before(new(was.Id, now.Member)) is { } member ? was.Column(member) : null;

    // Rows that repeat a value lose it, to be given one of their own.
    private void Deduplicate(PhysicalTable table, string column)
    {
        var name = Name(table);
        var quoted = Renderer.Quote(column);

        Line($"ALTER TABLE {name} ALTER COLUMN {quoted} DROP NOT NULL;");
        Line(
            $"INSERT INTO zz.exempt SELECT attrelid::bigint, attnum FROM pg_attribute WHERE attrelid = '{name.Replace("'", "''")}'::regclass AND attname = '{column}' "
                + $"AND EXISTS (SELECT 1 FROM {name} WHERE {quoted} IS NOT NULL GROUP BY {quoted} HAVING count(*) > 1);"
        );
        Line(
            $"UPDATE {name} t SET {quoted} = NULL WHERE EXISTS (SELECT 1 FROM {name} o WHERE o.{quoted} = t.{quoted} AND o.ctid < t.ctid);"
        );
    }

    // The column as it is numbered now, which what renames it later leaves as it is.
    private void Exempt(PhysicalTable table, string column) => Line(Exemption(table, column));

    private static string Exemption(PhysicalTable table, string column) =>
        $"INSERT INTO zz.exempt SELECT attrelid::bigint, attnum FROM pg_attribute WHERE attrelid = '{Name(table).Replace("'", "''")}'::regclass AND attname = '{column}';";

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

    private static string TypeOf(ColumnDef column) => Renderer.TypeName(column.DslType.Name);

    private static string Name(PhysicalTable table) => Renderer.QualifyTable(table.Declared.Table);

    private void Line(string sql) => _sql.AppendLine(sql);
}
