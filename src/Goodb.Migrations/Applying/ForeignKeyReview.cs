using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Migrations.Files;

namespace Goodb.Migrations.Applying;

/// <summary>
/// Compares the foreign key delete rules of the applied migrations with those in the database (084).
/// </summary>
internal sealed record ForeignKeyReview(
    IReadOnlyList<string> Mismatched,
    IReadOnlyList<string> Warnings
)
{
    public static ForeignKeyReview Empty { get; } = new([], []);

    public IReadOnlyList<string> Notes => [.. Mismatched, .. Warnings];

    public static async ValueTask<ForeignKeyReview> OfAsync(
        ITableLookup catalog,
        IMigrationSource source,
        IReadOnlyList<MigrationName> applied,
        CancellationToken cancellationToken
    )
    {
        var mismatched = new List<string>();
        var warnings = new List<string>();

        foreach (var table in source.TablesAfter(applied).Where(x => x.ForeignKeys.Count > 0))
        {
            var found = await catalog
                .ForeignKeysOfAsync(table, cancellationToken)
                .ConfigureAwait(false);

            mismatched.AddRange(found.Mismatched);
            warnings.AddRange(found.Warnings);
        }

        return new ForeignKeyReview(mismatched, warnings);
    }
}
