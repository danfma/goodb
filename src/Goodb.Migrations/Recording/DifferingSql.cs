using Goodb.Migrations.Applying;
using Goodb.SourceGeneration.Migrations.Files;

namespace Goodb.Migrations.Recording;

/// <summary>A migration for which this version gives other SQL than the history holds of it.</summary>
/// <param name="File">The name of its file.</param>
/// <param name="Sql">What a run of it by this version would record.</param>
/// <param name="Differences">Where the two differ.</param>
internal sealed record DifferingSql(
    MigrationFileName File,
    string Sql,
    IReadOnlyList<StatementDifference> Differences
)
{
    /// <summary>The statements that <see cref="Shown"/> has, which are no words of Goodb.</summary>
    public IEnumerable<string> Cited => Differences.SelectMany(x => x.Applied.Concat(x.OfFile));

    /// <summary>What differs, for a person to judge.</summary>
    public string Shown =>
        $"{File.Label} does not run what it ran. " + string.Join("\n", Differences.Select(ShownAt));

    private static string ShownAt(StatementDifference difference) =>
        $"As applied:\n{Listed(difference.Applied)}\nand, of the file now:\n{Listed(difference.OfFile)}";

    private static string Listed(IReadOnlyList<string> statements) =>
        statements.Count == 0
            ? "  (no statement)"
            : string.Join("\n", statements.Select(x => "  " + x));
}

/// <summary>What the comparison of the history with the files gave.</summary>
/// <param name="Refusal">What no acceptance makes up for, or null.</param>
/// <param name="Differing">The migrations with other SQL, in the order of the history.</param>
internal sealed record SqlComparison(
    MigrationRefusal? Refusal,
    IReadOnlyList<DifferingSql> Differing
)
{
    public static SqlComparison Refused(MigrationRefusal refusal) => new(refusal, []);
}
