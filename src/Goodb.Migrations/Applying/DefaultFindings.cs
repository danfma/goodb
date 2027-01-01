using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Ir;

namespace Goodb.Migrations.Applying;

/// <summary>
/// The defaults of the applied migrations that an <c>insert</c> leaves to the table (125), against those that the table has.
/// </summary>
/// <param name="Differing">Columns without the <c>DEFAULT</c>, or with another one (<c>ORM645</c>).</param>
/// <param name="Warnings">Those that could not be compared.</param>
internal sealed record DefaultReview(
    IReadOnlyList<string> Differing,
    IReadOnlyList<string> Warnings
)
{
    public static DefaultReview Empty { get; } = new([], []);

    public IReadOnlyList<string> Notes => [.. Differing, .. Warnings];
}

/// <summary>A column that an <c>insert</c> leaves to its table, and the <c>DEFAULT</c> that the migrations give it.</summary>
/// <param name="Table">The table.</param>
/// <param name="Column">The column.</param>
/// <param name="Sql">What follows <c>DEFAULT</c>.</param>
internal sealed record ExpectedDefault(TableRef Table, ColumnDef Column, string Sql)
{
    /// <summary>Whether it calls a function of the database, which nothing but an insert runs.</summary>
    public bool IsCall => Column.CallDefault is not null;

    /// <param name="tables">The tables that are there, with the columns that are.</param>
    /// <param name="kept">The columns that are kept, of which nothing is asked.</param>
    /// <param name="defaultOf">The <c>DEFAULT</c> of a column in a database, or null where it gives none.</param>
    public static IReadOnlyList<ExpectedDefault> Of(
        IReadOnlyList<PhysicalTable> tables,
        IReadOnlySet<(string Entity, string Column)> kept,
        Func<ColumnDef, string?> defaultOf
    ) =>
        [
            .. from table in tables
            from column in table.Columns.Select(x => x.Definition)
            where
                column.IsLeftToTheTable
                && !kept.Contains((table.Declared.Entity ?? string.Empty, column.Name))
            let sql = defaultOf(column)
            where sql is not null
            select new ExpectedDefault(table.Table, column, sql),
        ];
}

/// <summary>How a <c>DEFAULT</c> of a database and that of the migrations stand to each other.</summary>
/// <param name="IsSame">Whether both give one value.</param>
/// <param name="Unread">Why they were not compared, or null.</param>
internal readonly record struct DefaultComparison(bool IsSame, string? Unread)
{
    public static DefaultComparison Of(bool isSame) => new(isSame, null);

    public static DefaultComparison NotCompared(string why) => new(false, why);
}

/// <summary>What is said of a <c>DEFAULT</c> that is not that of the migrations.</summary>
internal static class DefaultFindings
{
    public static string Missing(string table, string column, string declared, string remedy) =>
        $"{table} has no DEFAULT for {column}, and an insert that leaves the column out expects {declared} there. {remedy}";

    public static string Another(
        string table,
        string column,
        string actual,
        string declared,
        string remedy
    ) =>
        $"{table} has another DEFAULT for {column}: {actual}, and the migrations have {declared}. {remedy}";

    public static string Computed(string table, string column, string declared) =>
        $"{table} gives {column} a value of its own, generated or numbered, and the migrations have DEFAULT {declared}.";

    public static string NotCompared(string table, string column, string why) =>
        $"The DEFAULT of {column} of {table} was not compared with that of the migrations: {why}";
}
