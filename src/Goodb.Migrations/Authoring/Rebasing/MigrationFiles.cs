using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Migrations.Files;

namespace Goodb.Migrations.Authoring.Rebasing;

/// <summary>The migrations of a directory whose numbers may be anything, as two branches leave them.</summary>
/// <param name="All">The files that end as a migration does.</param>
/// <param name="Numbered">Those with the name of a migration, by number and then by name.</param>
internal sealed record MigrationFiles(
    IReadOnlyList<MigrationDirectoryFile> All,
    IReadOnlyList<NumberedMigration> Numbered
)
{
    public static MigrationFiles Of(IEnumerable<MigrationDirectoryFile> files)
    {
        var all = files.Where(x => MigrationDirectoryFile.IsMigration(x.Path)).ToList();
        var numbered = new List<NumberedMigration>();

        foreach (var file in all)
        {
            if (MigrationFileName.From(file.Path) is { } fileName)
            {
                numbered.Add(new NumberedMigration(file.Path, file.Text, fileName));
            }
        }

        return new MigrationFiles(
            all,
            [
                .. numbered
                    .OrderBy(x => x.FileName.Number)
                    .ThenBy(x => x.FileName.Name.Value, System.StringComparer.Ordinal),
            ]
        );
    }
}
