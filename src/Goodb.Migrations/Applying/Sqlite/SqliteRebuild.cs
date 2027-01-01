using System.Data.Common;
using System.Text.RegularExpressions;
using Goodb.Migrations.Changes;
using Goodb.Migrations.Changes.Sqlite;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Applying.Sqlite;

/// <summary>
/// The rebuild of a table, by the twelve steps that SQLite gives: a new table, the rows copied into it, the old one
/// dropped, the new one renamed, and the indexes and triggers made again. It runs inside the transaction of its
/// migration, with foreign keys off, which are checked before the commit.
/// </summary>
internal sealed class SqliteRebuild(SqliteCatalog catalog, SqliteAlteration alteration)
{
    private const string NewTable = "goodb_rebuild_";
    private const string Dropped = SqliteAlterationPlanner.Aside + "drop_";

    private static readonly SqliteRenderer Renderer = SqliteRenderer.Instance;

    // What KeepSequenceAsync writes. The number is of the rows, and no file says it.
    private static readonly Regex KeptNumber = new(
        @";\n(?:UPDATE main\.sqlite_sequence SET seq = max\(seq, \d+\) WHERE name = '(?:[^']|'')*' COLLATE NOCASE"
            + @"|INSERT INTO main\.sqlite_sequence \(name, seq\) SELECT '(?:[^']|'')*', \d+ WHERE NOT EXISTS "
            + @"\(SELECT 1 FROM main\.sqlite_sequence WHERE name = '(?:[^']|'')*' COLLATE NOCASE\))(?=;)",
        RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1)
    );

    // The names by which SQLite gives the number of a row, where no column has them.
    private static readonly string[] RowNames = ["rowid", "_rowid_", "oid"];

    private readonly string _name = alteration.Table;
    private readonly AlterSqliteTable _change = alteration.Change;
    private readonly List<string> _ran = [];

    private string Old => Renderer.Quote(_name);

    private string New => Renderer.Quote(NewTable + _name);

    /// <returns>The SQL that ran.</returns>
    public async ValueTask<string> RunAsync(
        SqliteTableDefinition real,
        CancellationToken cancellationToken
    )
    {
        var declared = _change.Before with { ForeignKeys = _change.KeysInDatabase };
        SqliteTableGuard.RefuseUnknown(_name, real, declared, _change.RemovedByName, _change.After);

        await SqliteTableGuard
            .RefuseDependentsAsync(catalog, _name, cancellationToken)
            .ConfigureAwait(false);

        var conditions = await ConditionsAsync(cancellationToken).ConfigureAwait(false);
        await RenameColumnsAsync(cancellationToken).ConfigureAwait(false);
        await RefuseMovedChecksAsync(cancellationToken).ConfigureAwait(false);
        var attached = await AttachedAsync(cancellationToken).ConfigureAwait(false);
        RefuseMovedIndexConditions(attached, conditions);

        var sequence = await SequenceAsync(cancellationToken).ConfigureAwait(false);

        await RunAsync(
                $"CREATE TABLE {New} ({Renderer.TableElements(_change.After)})",
                cancellationToken
            )
            .ConfigureAwait(false);

        await CopyAsync(cancellationToken).ConfigureAwait(false);
        await RunAsync($"DROP TABLE {Old}", cancellationToken).ConfigureAwait(false);

        await RunAsync($"ALTER TABLE {New} RENAME TO {Old}", cancellationToken)
            .ConfigureAwait(false);

        await MakeAgainAsync(attached, cancellationToken).ConfigureAwait(false);

        if (sequence is { } highest)
        {
            await KeepSequenceAsync(highest, cancellationToken).ConfigureAwait(false);
        }

        return string.Join(";\n", _ran);
    }

    // SQLite rewrites the indexes and triggers with the new names. A column that goes is renamed too, so that what
    // names it can be told: a name in quotes that no column has would be read as a text.
    private async ValueTask RenameColumnsAsync(CancellationToken cancellationToken)
    {
        var dropped = _change
            .Columns.Where(x => x.After is null)
            .Select((x, i) => (From: x.Before!, To: Dropped + i));

        foreach (var (from, to) in dropped.Concat(SqliteAlterationPlanner.Renames(_change)))
        {
            await RunAsync(
                    $"ALTER TABLE {Old} RENAME COLUMN {Renderer.Quote(from)} TO {Renderer.Quote(to)}",
                    cancellationToken
                )
                .ConfigureAwait(false);
        }
    }

    // The new table takes a check in SQL as it is written (061), and by now SQLite has given the columns their new names
    // in the check of the old one. Where the two differ, the text names a column that has moved: the new table would hold
    // the rule over whichever column has that name now, or could not be made.
    private async ValueTask RefuseMovedChecksAsync(CancellationToken cancellationToken)
    {
        var kept = (_change.After.TableConstraints ?? [])
            .Where(x => x.Condition is SqlCondition && IsInBefore(x) && !_change.IsWrittenAgain(x))
            .Select(x => x.Name)
            .ToHashSet(SqliteNameComparer.Instance);

        if (kept.Count == 0)
        {
            return;
        }

        var sql = await catalog.TableSqlAsync(_name, cancellationToken).ConfigureAwait(false);
        var moved = SqliteTableDefinition.Of(sql!).Rules;

        var written = SqliteTableDefinition.Of(
            $"CREATE TABLE {New} ({Renderer.TableElements(_change.After)})"
        );

        // One that the table lacks is made again, as every rebuild does.
        var broken = written.Rules.FirstOrDefault(x =>
            x.Name is { } name
            && kept.Contains(name)
            && moved.Where(y => SqliteNameComparer.Instance.Equals(y.Name, name)).ToList()
                is { Count: > 0 } there
            && there.All(y => y.Says != x.Says)
        );

        if (broken is not null)
        {
            throw SqliteTableGuard.Lost(
                _name,
                $"has the check \"{broken.Name}\", whose SQL names a column that is renamed or dropped; remove it, or write "
                    + "its new SQL, in the same migration"
            );
        }
    }

    // What the condition of each index of the table says, by its name, before this rebuild renames anything.
    private async ValueTask<IReadOnlyDictionary<string, string>> ConditionsAsync(
        CancellationToken cancellationToken
    )
    {
        var attached = await catalog.AttachedAsync(_name, cancellationToken).ConfigureAwait(false);

        return attached
            .Where(x => x.Type == "index")
            .ToDictionary(
                x => x.Name,
                x => string.Join(" ", ConditionOf(x.Sql)),
                SqliteNameComparer.Instance
            );
    }

    // SQLite has rewritten the index of the old table with the new names, and would be made again as it is now. Where
    // its SQL names a column that has moved, what is made from the schema afterwards would be over whichever column has
    // that name by then (061, for an index of 063). The text alone tells nothing: an index that was adopted says its
    // condition as who made it wrote it. So a text that is not that of the schema is refused when the renames of this
    // rebuild changed it, or when it names other columns, as after the rename of an earlier statement.
    private void RefuseMovedIndexConditions(
        IReadOnlyList<SqliteObject> attached,
        IReadOnlyDictionary<string, string> conditions
    )
    {
        foreach (var index in _change.After.Indexes)
        {
            if (index.Condition is not SqlCondition condition)
            {
                continue;
            }

            var name = Renderer.IndexName(_change.After.Table, index);
            var written = Renderer.IndexCondition(condition);

            var moved = attached.Any(x =>
                x.Type == "index"
                && SqliteNameComparer.Instance.Equals(x.Name, name)
                && !Said(x.Sql).Contains(Said(written), StringComparison.Ordinal)
                && (
                    conditions.GetValueOrDefault(x.Name) != string.Join(" ", ConditionOf(x.Sql))
                    || !ColumnsNamed(ConditionOf(x.Sql)).SetEquals(ColumnsNamed(Tokens(written)))
                )
            );

            if (moved)
            {
                throw SqliteTableGuard.Lost(
                    _name,
                    $"has the index \"{name}\", whose condition in the database names a column that is renamed, or other "
                        + "columns than the SQL of the schema does; in this migration or one before it, remove the index "
                        + "and add it again with the SQL of the columns as they are now called"
                );
            }
        }
    }

    // The columns of the table that the SQL names.
    private HashSet<string> ColumnsNamed(IEnumerable<SqliteToken> sql)
    {
        var columns = _change
            .Columns.SelectMany(x => new[] { x.Before, x.After?.Name })
            .OfType<string>()
            .ToHashSet(SqliteNameComparer.Instance);

        return sql.Where(x =>
                x.Kind is SqliteTokenKind.Word or SqliteTokenKind.Name && columns.Contains(x.Value)
            )
            .Select(x => x.Value)
            .ToHashSet(SqliteNameComparer.Instance);
    }

    private bool IsInBefore(ConstraintDef constraint) =>
        _change.Before.TableConstraints?.Any(x =>
            x.Name == constraint.Name && x.Condition == constraint.Condition
        ) == true;

    private async ValueTask<IReadOnlyList<SqliteObject>> AttachedAsync(
        CancellationToken cancellationToken
    )
    {
        var attached = await catalog.AttachedAsync(_name, cancellationToken).ConfigureAwait(false);

        var broken = attached.FirstOrDefault(x =>
            x.Sql.Contains(Dropped, StringComparison.OrdinalIgnoreCase)
        );

        return broken is null
            ? attached
            : throw SqliteTableGuard.Lost(
                _name,
                $"has the {broken.Type} \"{broken.Name}\", which names a column that is dropped"
            );
    }

    // The highest number that the table has given, which the rows alone do not tell once the last one is deleted.
    private async ValueTask<long?> SequenceAsync(CancellationToken cancellationToken)
    {
        var isThere = await catalog
            .NumberAsync(
                "SELECT count(*) FROM main.sqlite_schema WHERE name = 'sqlite_sequence'",
                cancellationToken
            )
            .ConfigureAwait(false);

        if (isThere == 0)
        {
            return null;
        }

        var given = await catalog
            .RowsAsync(
                "SELECT seq FROM main.sqlite_sequence WHERE name = @p1 COLLATE NOCASE",
                static x => x.GetValue<long>(0),
                cancellationToken,
                _name
            )
            .ConfigureAwait(false);

        return given.Count == 0 ? null : given.Max();
    }

    // KeptNumber reads this text, and changes with it.
    // In 'main': a temporary table that counts up has a sequence of its own, which stands before this one.
    private async ValueTask KeepSequenceAsync(long highest, CancellationToken cancellationToken)
    {
        var isNumbered = _change.After.Columns.Any(x => x.IsGenerated);

        if (!isNumbered)
        {
            return;
        }

        var name = "'" + _name.Replace("'", "''") + "'";

        await RunAsync(
                $"UPDATE main.sqlite_sequence SET seq = max(seq, {highest}) WHERE name = {name} COLLATE NOCASE",
                cancellationToken
            )
            .ConfigureAwait(false);

        await RunAsync(
                $"INSERT INTO main.sqlite_sequence (name, seq) SELECT {name}, {highest} WHERE NOT EXISTS "
                    + $"(SELECT 1 FROM main.sqlite_sequence WHERE name = {name} COLLATE NOCASE)",
                cancellationToken
            )
            .ConfigureAwait(false);
    }

    private async ValueTask CopyAsync(CancellationToken cancellationToken)
    {
        var rowId = await RowIdAsync(cancellationToken).ConfigureAwait(false);

        // What SQLite computes (116) is computed again in the new table.
        var columns = _change
            .Columns.Where(x =>
                x.After is { Kept: null } && (x.Before is not null || x.Fill is not null)
            )
            .Select(x => (Target: Renderer.Quote(x.After!.Name), Source: SourceOf(x)));

        var copied = RowNumber(rowId).Select(x => (Target: x, Source: x)).Concat(columns).ToList();

        try
        {
            await RunAsync(
                    $"INSERT INTO {New} ({string.Join(", ", copied.Select(x => x.Target))}) "
                        + $"SELECT {string.Join(", ", copied.Select(x => x.Source))} FROM {Old}",
                    cancellationToken
                )
                .ConfigureAwait(false);
        }
        catch (DbException failure) when (RefusingRows(failure) is { } rows)
        {
            throw new StatementRefusedException(
                DiagnosticDescriptors.ExistingRowsRefuse,
                $"{rows.Problem} {rows.Query}",
                [rows.Query]
            );
        }

        await RefuseALossAsync(rowId, cancellationToken).ConfigureAwait(false);
    }

    private static string SourceOf(SqliteColumn column)
    {
        if (column.Fill is not { } fill)
        {
            return Renderer.Quote(column.After!.Name);
        }

        var value = Renderer.DefaultExpression(fill);

        return column.Before is null
            ? value
            : $"coalesce({Renderer.Quote(column.After!.Name)}, {value})";
    }

    // The name under which the number of a row is copied, when no column of the new table is that number. What refers
    // to a row by it, as an index of texts, then still finds the row.
    private async ValueTask<string?> RowIdAsync(CancellationToken cancellationToken)
    {
        var keys = await catalog
            .TextsAsync(
                "SELECT type FROM pragma_table_xinfo(@p1, 'main') WHERE pk > 0",
                cancellationToken,
                NewTable + _name
            )
            .ConfigureAwait(false);

        var isAColumn = keys is [var type] && SqliteNameComparer.Instance.Equals(type, "INTEGER");

        var taken = _change
            .After.Columns.Select(x => x.Name)
            .ToHashSet(SqliteNameComparer.Instance);

        if (isAColumn)
        {
            return null;
        }

        return RowNames.FirstOrDefault(x => !taken.Contains(x))
            ?? throw SqliteTableGuard.Lost(
                _name,
                "has columns of every name that SQLite gives the number of a row"
            );
    }

    private static IEnumerable<string> RowNumber(string? rowId) => rowId is null ? [] : [rowId];

    // Every row is there, and every value of a column that keeps its type and is given none.
    private async ValueTask RefuseALossAsync(string? rowId, CancellationToken cancellationToken)
    {
        var same = _change
            .Columns.Where(x =>
                x is { Before: { } before, After: { Kept: null } after, Fill: null }
                && TypeOf(before) == Renderer.TypeName(after.DslType)
            )
            .Select(x => $"quote({Renderer.Quote(x.After!.Name)})");

        var values = string.Join(", ", RowNumber(rowId).Concat(same));

        var lost = await catalog
            .NumberAsync(
                $"SELECT (SELECT count(*) FROM {Old}) - (SELECT count(*) FROM {New})"
                    + (
                        values.Length == 0
                            ? string.Empty
                            : $" + (SELECT count(*) FROM (SELECT {values} FROM {Old} EXCEPT SELECT {values} FROM {New}))"
                    ),
                cancellationToken
            )
            .ConfigureAwait(false);

        if (lost != 0)
        {
            throw SqliteTableGuard.Lost(
                _name,
                "did not keep every row and value when it was copied"
            );
        }
    }

    private string TypeOf(string before) =>
        Renderer.TypeName(_change.Before.Columns.First(x => x.Name == before).DslType);

    // The rows that a rule of the new table refuses, by what SQLite says of it.
    private RowsThatRefuse? RefusingRows(DbException failure)
    {
        var said = failure.Message;

        if (Failed(said, "NOT NULL") is { } column)
        {
            var before = BeforeNameOf(column);

            return before is null
                ? new RowsThatRefuse(
                    SqliteRefusals.NotNull,
                    $"{Old} has rows, and they have no value for {Renderer.Quote(column)}.",
                    $"SELECT * FROM {Old};"
                )
                : SqliteRefusals.RowsWithout(_name, before);
        }

        if (Failed(said, "UNIQUE") is { } columns)
        {
            var names = columns
                .Split(", ")
                .Select(x => x[(x.LastIndexOf('.') + 1)..])
                .Select(x => BeforeNameOf(x) ?? x)
                .ToList();

            return SqliteRefusals.Repeated(_name, [.. names.Select(Renderer.Quote)]);
        }

        var check = Failed(said, "CHECK") is { } name
            ? _change.After.TableConstraints?.FirstOrDefault(x => x.Name == name)
            : null;

        return check is null ? null : SqliteRefusals.RowsOutside(_name, check);
    }

    // What follows "KIND constraint failed: ", without the name of the table of a column.
    private static string? Failed(string message, string kind)
    {
        var said = kind + " constraint failed: ";
        var at = message.IndexOf(said, StringComparison.Ordinal);

        if (at < 0)
        {
            return null;
        }

        var rest = message[(at + said.Length)..].TrimEnd('\'', '.');

        return kind == "NOT NULL" ? rest[(rest.LastIndexOf('.') + 1)..] : rest;
    }

    private string? BeforeNameOf(string after) =>
        _change.Columns.FirstOrDefault(x => x.After?.Name == after)?.Before;

    private async ValueTask MakeAgainAsync(
        IReadOnlyList<SqliteObject> attached,
        CancellationToken cancellationToken
    )
    {
        foreach (var made in attached)
        {
            try
            {
                await RunAsync(made.Sql, cancellationToken).ConfigureAwait(false);
            }
            catch (DbException failure)
            {
                throw SqliteTableGuard.Lost(
                    _name,
                    $"has the {made.Type} \"{made.Name}\", which cannot be made again: {failure.Message}"
                );
            }
        }
    }

    private async ValueTask RunAsync(string sql, CancellationToken cancellationToken)
    {
        await catalog.ExecuteAsync(sql, cancellationToken).ConfigureAwait(false);
        _ran.Add(sql);
    }

    // The tokens of a statement as one text, so that the layout and the case of what SQLite stores make no difference.
    private static string Said(string sql) => string.Join(" ", Tokens(sql));

    private static List<SqliteToken> Tokens(string sql) => SqliteToken.Of(sql) ?? [];

    // What a 'CREATE INDEX' says after 'WHERE'.
    private static IEnumerable<SqliteToken> ConditionOf(string sql) =>
        Tokens(sql).SkipWhile(x => !x.Is("WHERE")).Skip(1);

    /// <summary>The SQL of a record without the numbers that its rebuilds kept (<see cref="KeepSequenceAsync"/>).</summary>
    public static string WithoutKeptNumbers(string sql) => KeptNumber.Replace(sql, string.Empty);
}
