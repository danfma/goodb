using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Replay;

/// <summary>A file of a directory of migrations as it is given: its path and its text.</summary>
internal readonly record struct MigrationSource(string Path, string Text);

/// <summary>A migration whose file name says its place.</summary>
/// <param name="Path">The path of the file.</param>
/// <param name="Text">Its contents.</param>
/// <param name="Number">Its place in the order.</param>
/// <param name="Name">Its name, without the number.</param>
/// <param name="Label">The name of the file without <c>.goqm</c>, as messages write it.</param>
internal sealed record NumberedMigration(
    string Path,
    string Text,
    int Number,
    string Name,
    string Label
);

/// <summary>
/// The migrations of a project in order, with what their names, their numbers and the lock show without reading a
/// statement (specs/031). The paths and texts are given: an analyzer does not read the disk.
/// </summary>
/// <param name="Files">The migrations by number; a file whose name gives none is left out.</param>
/// <param name="Lock">The lock, when there is one that reads.</param>
/// <param name="Diagnostics"><c>ORM231</c> to <c>ORM235</c> and <c>ORM248</c>.</param>
internal sealed record MigrationSet(
    EquatableArray<NumberedMigration> Files,
    MigrationLock? Lock,
    EquatableArray<DiagnosticInfo> Diagnostics
)
{
    public const string Extension = ".goqm";

    private const int FewestDigits = 4;
    private const string RebaseOrLock = "Run 'goodb migration rebase' or 'lock'.";

    public static MigrationSet Read(
        IReadOnlyList<MigrationSource> migrations,
        IReadOnlyList<MigrationSource> locks,
        NamingConvention convention
    )
    {
        var diagnostics = new List<DiagnosticInfo>();
        var files = Numbered(migrations, diagnostics);
        var numbersAreRight = CheckOrder(files, diagnostics) && diagnostics.Count == 0;
        var given = locks.OrderBy(x => x.Path, StringComparer.Ordinal).ToList();

        foreach (var extra in given.Skip(1))
        {
            diagnostics.Add(
                Mismatch(
                    StartOf(extra.Path),
                    $"There is more than one {MigrationLock.FileName}: a project has one directory of migrations."
                )
            );
        }

        var read = given.Count == 1 ? MigrationLock.Read(given[0].Path, given[0].Text) : null;

        if (given.Count == 0 && migrations.Count > 0)
        {
            var first = migrations.OrderBy(x => x.Path, StringComparer.Ordinal).First();

            diagnostics.Add(
                Mismatch(
                    StartOf(first.Path),
                    $"There is no {MigrationLock.FileName} beside the migrations. Run 'goodb migration lock'."
                )
            );
        }
        else if (read is { Diagnostics.Count: > 0 })
        {
            diagnostics.AddRange(read.Diagnostics);
            read = null;
        }
        else if (read is not null && (migrations.Count > 0 || read.Entries.Count > 0))
        {
            CheckConvention(read, convention, diagnostics);

            if (numbersAreRight)
            {
                CheckLines(read, files, diagnostics);
            }
        }

        return new MigrationSet(
            new EquatableArray<NumberedMigration>([.. files]),
            read,
            new EquatableArray<DiagnosticInfo>([.. diagnostics])
        );
    }

    private static List<NumberedMigration> Numbered(
        IReadOnlyList<MigrationSource> migrations,
        List<DiagnosticInfo> diagnostics
    )
    {
        var files = new List<NumberedMigration>();

        foreach (var source in migrations.OrderBy(x => x.Path, StringComparer.Ordinal))
        {
            var fileName = source.Path.Split('/', '\\').Last();
            var label = fileName.EndsWith(Extension, StringComparison.Ordinal)
                ? fileName.Substring(0, fileName.Length - Extension.Length)
                : fileName;
            var separator = label.IndexOf('_');
            var name = label.Substring(separator + 1);

            if (
                separator >= FewestDigits
                && int.TryParse(
                    label.Substring(0, separator),
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var number
                )
                && number > 0
                && MigrationLock.IsMigrationName(name)
            )
            {
                files.Add(new NumberedMigration(source.Path, source.Text, number, name, label));
            }
            else
            {
                diagnostics.Add(
                    Mismatch(
                        StartOf(source.Path),
                        $"'{fileName}' is not the name of a migration, which is its number in at least four digits, '_' "
                            + $"and a name of a-z, 0-9 and '_', such as 0001_create_shop{Extension}."
                    )
                );
            }
        }

        return
        [
            .. files
                .OrderBy(x => x.Number)
                .ThenBy(x => x.Name, StringComparer.Ordinal)
                .ThenBy(x => x.Path, StringComparer.Ordinal),
        ];
    }

    // The numbers are 1, 2, 3 without a gap, and a name appears once. Whether they are.
    private static bool CheckOrder(
        List<NumberedMigration> files,
        List<DiagnosticInfo> diagnostics
    )
    {
        var before = diagnostics.Count;
        NumberedMigration? previous = null;

        foreach (var file in files)
        {
            if (previous?.Number == file.Number)
            {
                diagnostics.Add(
                    Report(
                        DiagnosticDescriptors.RepeatedMigrationNumber,
                        file,
                        previous.Label,
                        file.Label,
                        Text(file.Number)
                    )
                );

                continue;
            }

            var expected = (previous?.Number ?? 0) + 1;

            if (file.Number != expected)
            {
                diagnostics.Add(
                    Report(
                        DiagnosticDescriptors.MissingMigrationNumber,
                        file,
                        Text(expected),
                        previous is null
                            ? $"{file.Label} is the first"
                            : $"{previous.Label} is followed by {file.Label}"
                    )
                );
            }

            previous = file;
        }

        var names = new Dictionary<string, NumberedMigration>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in files)
        {
            if (names.TryGetValue(file.Name, out var first))
            {
                diagnostics.Add(
                    Report(
                        DiagnosticDescriptors.RepeatedMigrationName,
                        file,
                        first.Label,
                        file.Label
                    )
                );
            }
            else
            {
                names.Add(file.Name, file);
            }
        }

        return diagnostics.Count == before;
    }

    private static void CheckConvention(
        MigrationLock read,
        NamingConvention convention,
        List<DiagnosticInfo> diagnostics
    )
    {
        if (read.Convention == convention)
        {
            return;
        }

        diagnostics.Add(
            Mismatch(
                StartOf(read.Path),
                $"The migrations were written under the naming convention {Written(read.Convention)} and the project "
                    + $"has {Written(convention)}. A project with migrations cannot change its GoodbNamingConvention."
            )
        );
    }

    // The lines name the files, in the same order; a hash that is stale is only a warning.
    private static void CheckLines(
        MigrationLock read,
        List<NumberedMigration> files,
        List<DiagnosticInfo> diagnostics
    )
    {
        var listed = read.Entries.ToDictionary(x => x.Name, StringComparer.Ordinal);
        var present = new HashSet<string>(files.Select(x => x.Name), StringComparer.Ordinal);
        var unlisted = files.Where(x => !listed.ContainsKey(x.Name)).ToList();
        var fileless = read.Entries.Where(x => !present.Contains(x.Name)).ToList();

        foreach (var file in unlisted)
        {
            diagnostics.Add(
                Mismatch(
                    read.End,
                    $"{MigrationLock.FileName} does not list {file.Label}. {RebaseOrLock}"
                )
            );
        }

        foreach (var entry in fileless)
        {
            diagnostics.Add(
                Mismatch(
                    entry.Location,
                    $"{MigrationLock.FileName} lists '{entry.Name}', which no file has. {RebaseOrLock}"
                )
            );
        }

        if (unlisted.Count == 0 && fileless.Count == 0)
        {
            var moved = files.Zip(read.Entries, (file, entry) => (file, entry))
                .FirstOrDefault(x => x.file.Name != x.entry.Name);

            if (moved.entry is not null)
            {
                diagnostics.Add(
                    Mismatch(
                        moved.entry.Location,
                        $"{MigrationLock.FileName} lists '{moved.entry.Name}' where {moved.file.Label} is. "
                            + RebaseOrLock
                    )
                );
            }
        }

        foreach (var file in files)
        {
            if (
                listed.TryGetValue(file.Name, out var entry)
                && entry.Hash != MigrationHash.Of(file.Text)
            )
            {
                diagnostics.Add(
                    new DiagnosticInfo(
                        DiagnosticDescriptors.StaleMigrationHash,
                        entry.Location,
                        new EquatableArray<string>([file.Label])
                    )
                );
            }
        }
    }

    private static string Written(NamingConvention convention) =>
        convention == NamingConvention.Verbatim ? "verbatim" : "snake_case";

    private static string Text(int number) => number.ToString(CultureInfo.InvariantCulture);

    private static LocationInfo StartOf(string path) => new(path, default, default);

    private static DiagnosticInfo Mismatch(LocationInfo location, string message) =>
        new(
            DiagnosticDescriptors.MigrationLockMismatch,
            location,
            new EquatableArray<string>([message])
        );

    private static DiagnosticInfo Report(
        DiagnosticDescriptor descriptor,
        NumberedMigration file,
        params string[] arguments
    ) => new(descriptor, StartOf(file.Path), new EquatableArray<string>(arguments));
}
