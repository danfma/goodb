using Goodb.Migrations.Applying;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Migrations.Files;

namespace Goodb.Migrations.Recording;

/// <summary>
/// The converted migrations that only a person can take as they are, by their names: <c>--accept</c> of
/// <c>mark --converted</c>.
/// </summary>
/// <param name="withoutSql">Those that the history holds no SQL of.</param>
/// <param name="differing">Those for which this version gives other SQL.</param>
internal sealed class AcceptanceNeeded(
    IReadOnlyList<MigrationName> withoutSql,
    IReadOnlyList<DifferingSql> differing
)
{
    private IEnumerable<MigrationName> Names =>
        withoutSql.Concat(differing.Select(x => x.File.Name));

    /// <summary>Whether that migration is one of them.</summary>
    public bool IsOf(MigrationName? name) => Names.Any(x => x == name);

    /// <summary>
    /// What is left to accept, each kind with what there is to look at, and the one command that accepts all; or null.
    /// </summary>
    public MigrationRefusal? RefusalBut(IReadOnlySet<MigrationName?> accepted)
    {
        var unproven = withoutSql.Where(x => !accepted.Contains(x)).ToList();
        var different = differing.Where(x => !accepted.Contains(x.File.Name)).ToList();

        if (unproven.Count == 0 && different.Count == 0)
        {
            return null;
        }

        var said = new List<string>();

        if (unproven.Count > 0)
        {
            said.Add(
                "These were recorded without SQL, by 'mark' or 'baseline', so nothing shows that their files changed "
                    + $"nothing: {string.Join(", ", unproven)}. Look at what changed in them."
            );
        }

        said.AddRange(different.Select(x => x.Shown));

        if (different.Count > 0)
        {
            said.Add("This version of Goodb may write other SQL for the same file.");
        }

        said.Add(
            "A converted file changes nothing: where one has a change of yours, restore it, and write a new migration. "
                + "Where none has, take them as they are, by name, with "
                + $"'goodb migration mark --converted --accept {string.Join(",", Names)}', which runs nothing."
        );

        return MigrationRefusal.Of(
            DiagnosticDescriptors.BaselineRefused,
            "Nothing was recorded. " + string.Join("\n", said)
        ) with
        {
            Cited = [.. different.SelectMany(x => x.Cited)],
        };
    }
}
