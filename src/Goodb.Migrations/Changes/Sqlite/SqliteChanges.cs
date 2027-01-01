using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;

namespace Goodb.Migrations.Changes.Sqlite;

/// <summary>A column of a table as it was and as it is to be; one of the two is missing when it comes or goes.</summary>
/// <param name="Before">Its name before the change, or null for a new column.</param>
/// <param name="After">What it is to be, or null for a column that goes.</param>
/// <param name="Fill">The value that the rows which are there get where they have none.</param>
internal sealed record SqliteColumn(string? Before, ColumnDef? After, ColumnLiteral? Fill);

/// <summary>
/// One table as it is in the database and as it is to be, with its foreign keys, which SQLite declares with the table.
/// Whether <c>ALTER TABLE</c> gets it there or the table is rebuilt is for who writes the statements to say, and in the
/// end for what the database holds.
/// </summary>
internal sealed class AlterSqliteTable : DatabaseChange
{
    public AlterSqliteTable(
        CreateTableStatement before,
        IReadOnlyList<ForeignKeyDef> keysInDatabase,
        CreateTableStatement after,
        IReadOnlyList<SqliteColumn> columns,
        IReadOnlyList<string> removedByName
    )
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(keysInDatabase);
        ArgumentNullException.ThrowIfNull(after);

        Before = before;
        KeysInDatabase = keysInDatabase;
        After = after;
        Columns = columns;
        RemovedByName = removedByName;
    }

    /// <summary>
    /// The table as it was, under the name that it has after the change. A key says a column of a target that is altered
    /// later by its old name, here and in <see cref="After"/>, which the database rewrites then.
    /// </summary>
    public CreateTableStatement Before { get; }

    /// <summary>
    /// The foreign keys of <see cref="Before"/> as the database says them when this change begins: a column of this table
    /// still has its old name too.
    /// </summary>
    public IReadOnlyList<ForeignKeyDef> KeysInDatabase { get; }

    public CreateTableStatement After { get; }

    public IReadOnlyList<SqliteColumn> Columns { get; }

    /// <summary>The constraints that <c>remove constraint "…"</c> takes away, if they are there.</summary>
    public IReadOnlyList<string> RemovedByName { get; }

    /// <summary>The checks in SQL that are dropped and added again, although their text is the same.</summary>
    public IReadOnlyList<string> ChecksWrittenAgain { get; init; } = [];

    public override string? Deletes
    {
        get
        {
            var table = SqliteRenderer.TableName(Before.Table);

            // One that SQLite computes from the others (116) takes nothing with it.
            var dropped = Columns
                .Where(x => x.After is null)
                .Where(x => !Before.Columns.Any(y => y.Name == x.Before && y.Kept is not null))
                .Select(x => $"column \"{table}\".\"{x.Before}\"")
                .ToList();

            return dropped.Count == 0 ? null : string.Join(", ", dropped);
        }
    }

    public override IEnumerable<string> Schemas => After.Table.Schema is { } schema ? [schema] : [];

    /// <summary>The same change of a table that has one of the new columns already.</summary>
    public AlterSqliteTable Having(ColumnDef column) =>
        new(
            Before with
            {
                Columns = [.. Before.Columns, column],
            },
            KeysInDatabase,
            After,
            [
                .. Columns.Select(x =>
                    x.Before is null && x.After?.Name == column.Name
                        ? x with
                        {
                            Before = column.Name,
                        }
                        : x
                ),
            ],
            RemovedByName
        )
        {
            ChecksWrittenAgain = ChecksWrittenAgain,
        };

    public bool IsWrittenAgain(ConstraintDef check) => ChecksWrittenAgain.Contains(check.Name);
}

/// <summary>Drops a table. The columns that the migrations know of it are looked for first: any other is lost with it.</summary>
internal sealed class DropSqliteTable(CreateTableStatement table) : DatabaseChange
{
    public CreateTableStatement Table { get; } = table;

    public override string Deletes => $"table \"{SqliteRenderer.TableName(Table.Table)}\"";

    public override IEnumerable<string> Schemas => Table.Table.Schema is { } schema ? [schema] : [];
}

/// <summary>Renames a table, by the names that the database has for it, which hold its module.</summary>
internal sealed class RenameSqliteTable(string from, string to, string? schema) : DatabaseChange
{
    public string From { get; } = from;

    public string To { get; } = to;

    public override IEnumerable<string> Schemas => schema is null ? [] : [schema];
}
