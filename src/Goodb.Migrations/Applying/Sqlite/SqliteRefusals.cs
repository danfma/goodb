using System.Data.Common;
using Goodb.Migrations.Changes;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;

namespace Goodb.Migrations.Applying.Sqlite;

/// <summary>
/// The ways in which the rows of a table refuse a statement on SQLite, each with the query that finds them. SQLite gives
/// no SQLSTATE: its message says which kind of rule failed, and one of these names stands for it.
/// </summary>
internal static class SqliteRefusals
{
    public const string NotNull = "23502";
    public const string Unique = "23505";
    public const string Check = "23514";

    private static readonly SqliteRenderer Renderer = SqliteRenderer.Instance;

    /// <summary>Whether it is the rows that SQLite refuses, and not the statement.</summary>
    public static bool IsOfRows(DbException failure) =>
        failure.Message.Contains("constraint failed", StringComparison.Ordinal);

    public static RowsThatRefuse RowsWithout(string table, string column)
    {
        var (from, name) = (Renderer.Quote(table), Renderer.Quote(column));

        return new RowsThatRefuse(
            NotNull,
            $"{from} has rows with no {name}.",
            $"SELECT * FROM {from} WHERE {name} IS NULL;"
        );
    }

    public static RowsThatRefuse RowsOutside(string table, ConstraintDef constraint)
    {
        var from = Renderer.Quote(table);

        return new RowsThatRefuse(
            Check,
            $"{from} has rows that {Renderer.Quote(constraint.Name)} does not allow.",
            $"SELECT * FROM {from} WHERE NOT ({Renderer.CheckCondition(constraint)});"
        );
    }

    public static RowsThatRefuse Repeated(
        string table,
        IReadOnlyList<string> columns,
        string? condition = null
    )
    {
        var from = Renderer.Quote(table);
        var names = string.Join(", ", columns.Select(Renderer.Quote));

        var present = string.Join(" AND ", columns.Select(x => Renderer.Quote(x) + " IS NOT NULL"));

        // Of a partial index, only the rows that it takes repeat.
        var taken = condition is null ? present : $"{present} AND ({condition})";

        return new RowsThatRefuse(
            Unique,
            $"{from} has rows that repeat ({names}), which has to be unique.",
            $"SELECT {names}, count(*) FROM {from} WHERE {taken} GROUP BY {names} HAVING count(*) > 1;"
        );
    }
}
