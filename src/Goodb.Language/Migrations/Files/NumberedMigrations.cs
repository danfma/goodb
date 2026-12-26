using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Migrations.Files;

/// <summary>A migration whose file name says its place.</summary>
/// <param name="Path">The path of the file.</param>
/// <param name="Text">Its contents.</param>
/// <param name="FileName">What its file name says.</param>
internal sealed record NumberedMigration(string Path, string Text, MigrationFileName FileName);

/// <summary>
/// The migrations among some files by the numbers that their names give, which may be anything: two have one, or one is
/// left out, as two branches leave them.
/// </summary>
/// <param name="Files">Those with the name of a migration, by number, then by name.</param>
/// <param name="Unnamed"><c>ORM234</c> for each file that ends as a migration does and has not the name of one.</param>
internal sealed record NumberedMigrations(
    IReadOnlyList<NumberedMigration> Files,
    IReadOnlyList<DiagnosticInfo> Unnamed
)
{
    public static NumberedMigrations Of(IEnumerable<MigrationDirectoryFile> files)
    {
        var numbered = new List<NumberedMigration>();
        var unnamed = new List<DiagnosticInfo>();

        foreach (
            var file in files.Where(x =>
                MigrationDirectoryFile.IsMigrationOfEitherExtension(x.Path)
            )
        )
        {
            if (MigrationFileName.From(file.Path) is { } fileName)
            {
                numbered.Add(new NumberedMigration(file.Path, file.Text, fileName));
            }
            else
            {
                unnamed.Add(NotAName(file.Path));
            }
        }

        return new NumberedMigrations(
            [
                .. numbered
                    .OrderBy(x => x.FileName.Number)
                    .ThenBy(x => x.FileName.Name.Value, StringComparer.Ordinal)
                    .ThenBy(x => x.Path, StringComparer.Ordinal),
            ],
            unnamed
        );
    }

    /// <summary><c>ORM233</c> for each name that a file before has.</summary>
    public IEnumerable<DiagnosticInfo> RepeatedNames()
    {
        var names = new Dictionary<MigrationName, NumberedMigration>();

        foreach (var file in Files)
        {
            if (names.TryGetValue(file.FileName.Name, out var first))
            {
                yield return Report(
                    DiagnosticDescriptors.UnusableMigrationName,
                    file,
                    $"{first.FileName.Label} and {file.FileName.Label} have one name. Rename the one that is not "
                        + "applied."
                );
            }
            else
            {
                names.Add(file.FileName.Name, file);
            }
        }
    }

    /// <summary><c>ORM231</c> for each of <paramref name="files"/> whose number one before it has.</summary>
    /// <param name="files">Those that are asked about, by number.</param>
    /// <param name="advice">What to do about it.</param>
    public static IEnumerable<DiagnosticInfo> SharingNumbers(
        IEnumerable<NumberedMigration> files,
        string advice
    ) =>
        files
            .GroupBy(x => x.FileName.Number)
            .SelectMany(sharing =>
                sharing
                    .Skip(1)
                    .Select(x =>
                        Report(
                            DiagnosticDescriptors.RepeatedMigrationNumber,
                            x,
                            sharing.First().FileName.Label,
                            x.FileName.Label,
                            sharing.Key.ToString(CultureInfo.InvariantCulture),
                            advice
                        )
                    )
            );

    private static DiagnosticInfo NotAName(string path) =>
        new(
            DiagnosticDescriptors.MigrationLockMismatch,
            new LocationInfo(path, default, default),
            new EquatableArray<string>([WhatToName(path.Split('/', '\\').Last())])
        );

    private static string WhatToName(string fileName)
    {
        var said = $"'{fileName}' is not the name of a migration, which ";

        if (fileName.EndsWith(MigrationFileName.FormerExtension, StringComparison.Ordinal))
        {
            var renamed = System.IO.Path.ChangeExtension(fileName, MigrationFileName.Extension);

            return said + $"ends in '{MigrationFileName.Extension}'. Rename it to {renamed}.";
        }

        return said
            + "is its number in at least four digits, '_' and a name of a-z, 0-9 and '_', such as "
            + $"0001_create_shop{MigrationFileName.Extension}.";
    }

    private static DiagnosticInfo Report(
        DiagnosticDescriptor descriptor,
        NumberedMigration file,
        params string[] arguments
    ) =>
        new(
            descriptor,
            new LocationInfo(file.Path, default, default),
            new EquatableArray<string>(arguments)
        );
}
