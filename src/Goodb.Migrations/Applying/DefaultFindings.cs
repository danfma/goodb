using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;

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
    /// <summary>Whether the table is that of an external entity, which the migrations neither make nor change.</summary>
    public bool IsExternal { get; init; }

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
            select new ExpectedDefault(table.Table, column, sql)
            {
                IsExternal = table.External is not null,
            },
        ];
}

/// <summary>What a column of a database has; the text is empty for no <c>DEFAULT</c>.</summary>
/// <param name="Sql">The <c>DEFAULT</c>, as the database writes it.</param>
/// <param name="IsComputed">Whether the database gives the column a value of its own, generated or numbered.</param>
internal readonly record struct FoundDefault(string Sql, bool IsComputed);

/// <summary>How a <c>DEFAULT</c> of a database and that of the migrations stand to each other.</summary>
internal readonly record struct DefaultComparison
{
    private DefaultComparison(bool isSame, string? unread) => (IsSame, Unread) = (isSame, unread);

    /// <summary>Whether both give one value.</summary>
    public bool IsSame { get; }

    /// <summary>Why they were not compared, or null.</summary>
    public string? Unread { get; }

    public static DefaultComparison Of(bool isSame) => new(isSame, null);

    public static DefaultComparison NotCompared(string why) => new(false, why);
}

/// <summary>Gathers what is said of each column whose <c>DEFAULT</c> is not that of the migrations.</summary>
internal sealed class DefaultFindings
{
    private readonly List<string> _differing = [];

    private readonly List<string> _warnings = [];

    public DefaultReview Review => new(_differing, _warnings);

    /// <param name="renderer">How the database writes names.</param>
    /// <param name="declared">The column, with the default of the migrations.</param>
    /// <param name="found">What the table has.</param>
    /// <param name="remedyFor">What gives a column, of a table, the default of the migrations.</param>
    /// <param name="compare">Compares both, where the table has one.</param>
    public async ValueTask AddAsync(
        SqlDialectRendererBase renderer,
        ExpectedDefault declared,
        FoundDefault found,
        Func<string, string, string> remedyFor,
        Func<ValueTask<DefaultComparison>> compare
    )
    {
        var table = renderer.QualifyTable(declared.Table);
        var column = renderer.Quote(declared.Column.Name);

        // What is said of a table that is not ours is a warning, and 'ORM436' says that it has no default.
        var said = declared.IsExternal ? _warnings : _differing;

        if (found.IsComputed)
        {
            var remedy = declared.IsExternal
                ? "Declare the member '@generated' in place of '@default', have the table changed by who owns it, or assign the member."
                : "Declare the member '@generated' in place of '@default', or take the identity or the expression away from the column "
                    + "and give it that DEFAULT.";

            said.Add(
                $"{table} gives {column} a value of its own, generated or numbered, and {WhoHas(declared)} DEFAULT {declared.Sql}. {remedy}"
            );

            return;
        }

        if (found.Sql.Length == 0)
        {
            if (declared.IsExternal)
            {
                return;
            }

            _differing.Add(
                $"{table} has no DEFAULT for {column}, and an insert that leaves the column out expects {declared.Sql} there. {remedyFor(table, column)}"
            );

            return;
        }

        var comparison = await compare().ConfigureAwait(false);

        if (comparison.Unread is { } why)
        {
            _warnings.Add(
                $"The DEFAULT of {column} of {table} was not compared with that of {(declared.IsExternal ? "the external entity" : "the migrations")}: {why}"
            );
        }
        else if (!comparison.IsSame)
        {
            var remedy = declared.IsExternal
                ? "The table is not one of the migrations, and an insert that leaves the column out gets its value: change the "
                    + "'@default' of the external entity, have the table changed by who owns it, or assign the member."
                : remedyFor(table, column);

            said.Add(
                $"{table} has another DEFAULT for {column}: {found.Sql}, and {WhoHas(declared)} {declared.Sql}. {remedy}"
            );
        }
    }

    private static string WhoHas(ExpectedDefault declared) =>
        declared.IsExternal ? "the external entity has" : "the migrations have";
}
