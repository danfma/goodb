using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Authoring.Rebasing;

/// <summary>The migrations of a directory whose numbers may be anything, as two branches leave them.</summary>
/// <param name="All">The files that end as a migration does.</param>
/// <param name="Numbered">Those with the name of a migration, by number and then by name.</param>
internal sealed record MigrationFiles(
    IReadOnlyList<MigrationDirectoryFile> All,
    IReadOnlyList<NumberedMigration> Numbered
)
{
    /// <summary>A file whose name is none, and a name that two files have, whatever their order.</summary>
    public IEnumerable<DiagnosticInfo> Problems(NamingConvention convention)
    {
        // With a lock that lists nothing: what it says about the lock is left out.
        var set = MigrationSet.Read([
            .. All,
            new MigrationDirectoryFile(MigrationLock.FileName, MigrationLock.HeaderFor(convention)),
        ]);

        return set.Diagnostics.Where(x =>
            x.Descriptor == DiagnosticDescriptors.UnusableMigrationName
            || x.Location is { } location
                && MigrationDirectoryFile.IsMigration(location.FilePath)
                && MigrationFileName.From(location.FilePath) is null
        );
    }

    /// <summary><c>ORM231</c>, as for a directory, among the files that are asked about.</summary>
    public static List<DiagnosticInfo> SharingNumbers(IEnumerable<NumberedMigration> files) =>
        [
            .. files
                .GroupBy(x => x.FileName.Number)
                .SelectMany(sharing =>
                    sharing
                        .Skip(1)
                        .Select(x => new DiagnosticInfo(
                            DiagnosticDescriptors.RepeatedMigrationNumber,
                            new LocationInfo(x.Path, default, default),
                            new EquatableArray<string>([
                                sharing.First().FileName.Label,
                                x.FileName.Label,
                                sharing.Key.ToString(CultureInfo.InvariantCulture),
                                "Give one of them another.",
                            ])
                        ))
                ),
        ];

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
