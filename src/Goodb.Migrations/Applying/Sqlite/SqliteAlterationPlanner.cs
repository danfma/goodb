using Goodb.Migrations.Changes;
using Goodb.Migrations.Changes.Sqlite;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Applying.Sqlite;

/// <summary>
/// Says how one table gets from what it is to what it is to be: with the statements of <c>ALTER TABLE</c> that give
/// that table, or, where none does, with a rebuild (031, "SQLite").
/// </summary>
internal sealed class SqliteAlterationPlanner
{
    public const string Aside = "goodb_aside_";

    private static readonly SqliteRenderer Renderer = SqliteRenderer.Instance;

    private readonly AlterSqliteTable _change;
    private readonly string _name;
    private readonly string _table;
    private readonly Dictionary<string, string> _renamed;
    private readonly List<SqliteStep> _steps = [];

    private SqliteAlterationPlanner(AlterSqliteTable change)
    {
        _change = change;
        _name = SqliteRenderer.TableName(change.After.Table);
        _table = Renderer.QualifyTable(change.After.Table);

        // A column that goes has, in what is compared, a name that no column has.
        _renamed = change
            .Columns.Where(x => x.Before is not null)
            .ToDictionary(x => x.Before!, x => x.After?.Name ?? "\u0001" + x.Before);
    }

    private IEnumerable<ForeignKeyDef> KeysBefore => _change.Before.ForeignKeys ?? [];

    private IEnumerable<ForeignKeyDef> KeysAfter => _change.After.ForeignKeys ?? [];

    /// <summary>The alteration, or null when the two tables are one to the database.</summary>
    public static SqliteAlteration? Of(AlterSqliteTable change)
    {
        var planner = new SqliteAlterationPlanner(change);

        return planner.Plan();
    }

    private SqliteAlteration? Plan()
    {
        var mustRebuild =
            UniquesChange() || KeysAskForARebuild() || ColumnsAskForARebuild() || LeavesNoColumn();

        DropKeys();
        var added = DropChecks();
        DropColumns();
        RenameColumns();
        AddColumns();
        AlterColumns();
        AddChecks(added);

        if (!mustRebuild && _steps.Count == 0 && _change.RemovedByName.Count == 0)
        {
            return null;
        }

        var addedWithComputedDefault = _change
            .Columns.Where(x => x.Before is null && x.After is { } after && IsOfTheStatement(after))
            .Select(x => x.After!.Name)
            .ToList();

        return new SqliteAlteration(_name, _change, _steps, mustRebuild, addedWithComputedDefault);
    }

    // The key and the 'unique' constraints, by their columns: their names are not compared.
    private bool UniquesChange() =>
        !Indexed(_change.Before, _renamed)
            .SequenceEqual(Indexed(_change.After, []), StringComparer.Ordinal);

    private static IEnumerable<string> Indexed(
        CreateTableStatement table,
        Dictionary<string, string> renamed
    ) =>
        FoldedConstraints
            .DeclaredBy(table)
            .Where(x => x.Kind is ConstraintIrKind.PrimaryKey or ConstraintIrKind.Unique)
            .Select(x =>
                $"{x.Kind}({string.Join(",", x.Columns.Select(c => renamed.GetValueOrDefault(c, c)))})"
            )
            .Order(StringComparer.Ordinal);

    // SQLite adds a foreign key with its column alone, so none of several, and changes none.
    private bool KeysAskForARebuild() =>
        KeysAfter.Any(x =>
            !(x.Columns is [var only] && IsNew(only.Column) && IsTheOnlyKeyOver(only.Column))
            && !KeysBefore.Any(y => IsSame(y, x) && !LosesAColumn(y))
        );

    // A column is added with one key alone.
    private bool IsTheOnlyKeyOver(string column) =>
        KeysAfter.Count(x => x.Columns.Any(y => y.Column == column)) == 1;

    private bool ColumnsAskForARebuild() =>
        // SQLite adds to a table that is there no column that it computes and keeps (116).
        _change.Columns.Any(x => x is { Before: null, After.Kept: not null })
        || _change.Columns.Any(x =>
            x is { Before: { } before, After: { } after }
            && Column(before) is var old
            && (
                Renderer.TypeName(old.DslType) != Renderer.TypeName(after.DslType)
                || DefaultOf(old) != DefaultOf(after)
            )
        );

    private bool LeavesNoColumn() => _change.Columns.All(x => x.Before is null || x.After is null);

    // Those that go, and that name a column which stays or goes.
    private void DropKeys()
    {
        foreach (var key in KeysBefore)
        {
            if (!LosesAColumn(key) && KeysAfter.Any(x => IsSame(key, x)))
            {
                continue;
            }

            _steps.Add(
                new SqliteStep(
                    SqliteStep.DropOfConstraint(_name, key.Name),
                    SqliteStepKind.DropForeignKey,
                    KeyColumns: [.. key.Columns.Select(x => x.Column)],
                    Target: SqliteRenderer.TableName(key.References),
                    Name: key.Name,
                    TargetColumns: [.. key.Columns.Select(x => x.Referenced)],
                    DeleteRule: key.DeleteRule
                )
            );
        }
    }

    // Writes the drops and gives the checks that are to be added. One that only has another name is both, since SQLite
    // renames no constraint, and so is one that is written again.
    private IReadOnlyList<ConstraintDef> DropChecks()
    {
        var pairing = ConstraintPairs.Of(
            Checks(_change.Before).ToList(),
            Checks(_change.After).ToList(),
            _renamed,
            Renderer.CheckCondition
        );

        var made = pairing
            .Pairs.Where(x => x.Before.Name != x.After.Name || _change.IsWrittenAgain(x.Before))
            .ToList();

        foreach (var check in pairing.Removed.Concat(made.Select(x => x.Before)))
        {
            _steps.Add(
                new SqliteStep(
                    SqliteStep.DropOfConstraint(_name, check.Name),
                    SqliteStepKind.DropCheck,
                    Name: check.Name
                )
            );
        }

        return [.. pairing.Added, .. made.Select(x => x.After)];
    }

    private void DropColumns()
    {
        // One that SQLite computes goes before those that it reads (116), which it holds until then.
        var dropped = _change
            .Columns.Where(x => x.After is null)
            .OrderBy(x => Column(x.Before!).Kept is null);

        foreach (var column in dropped)
        {
            _steps.Add(
                new SqliteStep(
                    $"ALTER TABLE {_table} DROP COLUMN {Renderer.Quote(column.Before!)}",
                    SqliteStepKind.DropColumn,
                    Column: column.Before
                )
            );
        }
    }

    private void RenameColumns()
    {
        foreach (var (from, to) in Renames(_change))
        {
            _steps.Add(
                new SqliteStep(
                    $"ALTER TABLE {_table} RENAME COLUMN {Renderer.Quote(from)} TO {Renderer.Quote(to)}"
                )
            );
        }
    }

    /// <summary>
    /// The renames of the columns that stay, in an order in which each name is free when it is taken: names that are
    /// exchanged, or that differ in the case of their letters alone, go through one aside.
    /// </summary>
    public static IReadOnlyList<(string From, string To)> Renames(AlterSqliteTable change)
    {
        var moving = change
            .Columns.Where(x => x is { Before: not null, After: not null })
            .Where(x => x.Before != x.After!.Name)
            .Select(x => (From: x.Before!, To: x.After!.Name))
            .ToList();

        var isInTheWay = moving.Any(x =>
            moving.Any(y => SqliteNameComparer.Instance.Equals(y.From, x.To))
        );

        return isInTheWay
            ?
            [
                .. moving.Select((x, i) => (x.From, Aside + i)),
                .. moving.Select((x, i) => (Aside + i, x.To)),
            ]
            : moving;
    }

    // A required column is added without the rule, filled, and then held to it: rows that it refuses say so.
    private void AddColumns()
    {
        foreach (var column in _change.Columns.Where(x => x.Before is null && x.After is not null))
        {
            var definition = column.After!;
            var isWhole =
                definition is { NotNull: true }
                && DefaultOf(definition) is not null
                && column.Fill is null;

            var key = KeysAfter.FirstOrDefault(x =>
                x.Columns is [var only] && only.Column == definition.Name
            );

            var references = key is null ? string.Empty : Renderer.ColumnReferenceClause(key);

            var written = isWhole ? definition : definition with { NotNull = false };

            _steps.Add(
                new SqliteStep(
                    $"ALTER TABLE {_table} ADD COLUMN {Renderer.ColumnDefinition(written, tableKey: null)}{references}"
                )
            );

            if (column.Fill is { } fill)
            {
                _steps.Add(Fill(definition.Name, fill, onlyMissing: false));
            }

            if (definition.NotNull && !isWhole)
            {
                _steps.Add(Require(definition.Name));
            }
        }
    }

    private void AlterColumns()
    {
        foreach (var column in _change.Columns)
        {
            if (column is not { Before: { } before, After: { } after })
            {
                continue;
            }

            var old = Column(before);
            var (wasRequired, isRequired) = (IsRequired(old), IsRequired(after));

            if (wasRequired && !isRequired)
            {
                _steps.Add(
                    new SqliteStep(
                        $"ALTER TABLE {_table} ALTER COLUMN {Renderer.Quote(after.Name)} DROP NOT NULL"
                    )
                );
            }

            if (column.Fill is { } fill && !wasRequired)
            {
                _steps.Add(Fill(after.Name, fill, onlyMissing: true));
            }

            if (!wasRequired && isRequired)
            {
                _steps.Add(Require(after.Name));
            }
        }
    }

    private void AddChecks(IReadOnlyList<ConstraintDef> checks)
    {
        foreach (var check in checks)
        {
            _steps.Add(
                new SqliteStep(
                    $"ALTER TABLE {_table} ADD {Renderer.ConstraintDefinition(check)}",
                    Refusal: SqliteRefusals.RowsOutside(_name, check)
                )
            );
        }
    }

    private SqliteStep Fill(string column, ColumnLiteral value, bool onlyMissing)
    {
        var name = Renderer.Quote(column);
        var condition = onlyMissing ? $" WHERE {name} IS NULL" : string.Empty;

        return new SqliteStep(
            $"UPDATE {_table} SET {name} = {Renderer.DefaultExpression(value)}{condition}"
        );
    }

    private SqliteStep Require(string column) =>
        new(
            $"ALTER TABLE {_table} ALTER COLUMN {Renderer.Quote(column)} SET NOT NULL",
            Refusal: SqliteRefusals.RowsWithout(_name, column)
        );

    private ColumnDef Column(string before) => _change.Before.Columns.First(x => x.Name == before);

    private bool IsNew(string column) =>
        _change.Columns.Any(x => x.Before is null && x.After?.Name == column);

    private bool LosesAColumn(ForeignKeyDef before) =>
        before.Columns.Any(x => _change.Columns.Any(y => y.Before == x.Column && y.After is null));

    // A key as it was and one as it is to be, which are one to the database.
    private bool IsSame(ForeignKeyDef before, ForeignKeyDef after) =>
        SqliteRenderer.TableName(before.References) == SqliteRenderer.TableName(after.References)
        && before.DeleteRule == after.DeleteRule
        && before.CheckTime == after.CheckTime
        && before
            .SetNullColumns.Select(x => _renamed.GetValueOrDefault(x, x))
            .SequenceEqual(after.SetNullColumns)
        && before
            .Columns.Select(x => x with { Column = _renamed.GetValueOrDefault(x.Column, x.Column) })
            .SequenceEqual(after.Columns);

    // A pattern is not held by SQLite, which has no constraint to add nor to drop for it.
    private static IEnumerable<ConstraintDef> Checks(CreateTableStatement table) =>
        (table.TableConstraints ?? []).Where(x =>
            x.Kind is ConstraintIrKind.Check or ConstraintIrKind.Regex
            && Renderer.ConstraintDefinition(x).Length > 0
        );

    private static bool IsRequired(ColumnDef column) => column.NotNull || column.PrimaryKey;

    // A default that each row computes, which SQLite adds in place to a table without rows alone.
    private static bool IsOfTheStatement(ColumnDef column) =>
        column.Default == ColumnDefaults.Now
        || column.CallDefault is not null && DefaultOf(column) is not null;

    private static string? DefaultOf(ColumnDef column) => Renderer.ColumnDefaultOf(column);
}
