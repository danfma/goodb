using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Replay;

/// <summary>A file of a directory of migrations, a migration or the lock, as it is given.</summary>
internal readonly record struct MigrationDirectoryFile(string Path, string Text);

/// <summary>A migration whose file name says its place.</summary>
/// <param name="Path">The path of the file.</param>
/// <param name="Text">Its contents.</param>
/// <param name="FileName">What its file name says.</param>
internal sealed record NumberedMigration(string Path, string Text, MigrationFileName FileName);

/// <summary>
/// The migrations of a project in order, with what their names, their numbers and the lock show without reading a
/// statement (specs/031). The paths and texts are given: an analyzer does not read the disk.
/// </summary>
/// <param name="Files">The migrations by number; a file whose name gives none is left out.</param>
/// <param name="IsInOrder">
/// Whether <paramref name="Files"/> are all of the migrations, numbered 1, 2, 3 with no name twice. A replay needs that;
/// the rest of what <paramref name="Diagnostics"/> may say does not change what the files mean.
/// </param>
/// <param name="Lock">The lock, when there is one that reads.</param>
/// <param name="Diagnostics"><c>ORM231</c> to <c>ORM235</c> and <c>ORM248</c>.</param>
internal sealed record MigrationSet(
    EquatableArray<NumberedMigration> Files,
    bool IsInOrder,
    MigrationLock? Lock,
    EquatableArray<DiagnosticInfo> Diagnostics
)
{
    private const string RebaseOrLock = "Run 'goodb migration rebase' or 'lock'.";

    public static MigrationSet Read(
        IReadOnlyList<MigrationDirectoryFile> migrations,
        IReadOnlyList<MigrationDirectoryFile> locks,
        NamingConvention convention
    )
    {
        var diagnostics = new List<DiagnosticInfo>();
        var files = Numbered(migrations, diagnostics);
        CheckNumbers(files, diagnostics);
        CheckRepeatedNames(files, diagnostics);
        var isInOrder = diagnostics.Count == 0;
        var read = TheLock(migrations, locks, diagnostics);

        if (read is not null && (migrations.Count > 0 || read.Entries.Count > 0))
        {
            CheckConvention(read, convention, diagnostics);

            if (isInOrder)
            {
                CheckNames(read, files, diagnostics);
                CheckHashes(read, files, diagnostics);
            }
        }

        return new MigrationSet(
            new EquatableArray<NumberedMigration>([.. files]),
            isInOrder,
            read,
            new EquatableArray<DiagnosticInfo>([.. diagnostics])
        );
    }

    // The one lock of the directory, read; null, with what says why, when there is none that reads.
    private static MigrationLock? TheLock(
        IReadOnlyList<MigrationDirectoryFile> migrations,
        IReadOnlyList<MigrationDirectoryFile> locks,
        List<DiagnosticInfo> diagnostics
    )
    {
        var given = locks.OrderBy(x => x.Path, StringComparer.Ordinal).ToList();

        if (given.Count > 1)
        {
            diagnostics.AddRange(
                given
                    .Skip(1)
                    .Select(x =>
                        Mismatch(
                            StartOf(x.Path),
                            $"There is more than one {MigrationLock.FileName}: a project has one directory of migrations."
                        )
                    )
            );

            return null;
        }

        if (given.Count == 0)
        {
            ReportMissingLock(migrations, diagnostics);

            return null;
        }

        var read = MigrationLock.Read(given[0].Path, given[0].Text);
        diagnostics.AddRange(read.Diagnostics);

        return read.Diagnostics.Count == 0 ? read : null;
    }

    private static void ReportMissingLock(
        IReadOnlyList<MigrationDirectoryFile> migrations,
        List<DiagnosticInfo> diagnostics
    )
    {
        if (migrations.Count == 0)
        {
            return;
        }

        var first = migrations.OrderBy(x => x.Path, StringComparer.Ordinal).First();

        diagnostics.Add(
            Mismatch(
                StartOf(first.Path),
                $"There is no {MigrationLock.FileName} beside the migrations. Run 'goodb migration lock'."
            )
        );
    }

    private static List<NumberedMigration> Numbered(
        IReadOnlyList<MigrationDirectoryFile> migrations,
        List<DiagnosticInfo> diagnostics
    )
    {
        var files = new List<NumberedMigration>();

        foreach (var file in migrations.OrderBy(x => x.Path, StringComparer.Ordinal))
        {
            if (MigrationFileName.From(file.Path) is { } fileName)
            {
                files.Add(new NumberedMigration(file.Path, file.Text, fileName));
            }
            else
            {
                diagnostics.Add(
                    Mismatch(
                        StartOf(file.Path),
                        $"'{file.Path.Split('/', '\\').Last()}' is not the name of a migration, which is its number in at "
                            + "least four digits, '_' and a name of a-z, 0-9 and '_', such as "
                            + $"0001_create_shop{MigrationFileName.Extension}."
                    )
                );
            }
        }

        return
        [
            .. files
                .OrderBy(x => x.FileName.Number)
                .ThenBy(x => x.FileName.Name.Value, StringComparer.Ordinal)
                .ThenBy(x => x.Path, StringComparer.Ordinal),
        ];
    }

    // The numbers are 1, 2, 3 without a gap.
    private static void CheckNumbers(
        List<NumberedMigration> files,
        List<DiagnosticInfo> diagnostics
    )
    {
        NumberedMigration? previous = null;

        foreach (var file in files)
        {
            var (number, label) = (file.FileName.Number, file.FileName.Label);

            if (previous?.FileName.Number == number)
            {
                diagnostics.Add(
                    Report(
                        DiagnosticDescriptors.RepeatedMigrationNumber,
                        file,
                        previous.FileName.Label,
                        label,
                        Text(number)
                    )
                );

                continue;
            }

            var expected = (previous?.FileName.Number ?? 0) + 1;

            if (number != expected)
            {
                diagnostics.Add(
                    Report(
                        DiagnosticDescriptors.MissingMigrationNumber,
                        file,
                        Text(expected),
                        previous is null
                            ? $"{label} is the first"
                            : $"{previous.FileName.Label} is followed by {label}"
                    )
                );
            }

            previous = file;
        }
    }

    private static void CheckRepeatedNames(
        List<NumberedMigration> files,
        List<DiagnosticInfo> diagnostics
    )
    {
        var names = new Dictionary<MigrationName, NumberedMigration>();

        foreach (var file in files)
        {
            if (names.TryGetValue(file.FileName.Name, out var first))
            {
                diagnostics.Add(
                    Report(
                        DiagnosticDescriptors.RepeatedMigrationName,
                        file,
                        first.FileName.Label,
                        file.FileName.Label
                    )
                );
            }
            else
            {
                names.Add(file.FileName.Name, file);
            }
        }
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
                $"The migrations were written under the naming convention {NamingConventions.Written(read.Convention)} "
                    + $"and the project has {NamingConventions.Written(convention)}. A project with migrations cannot "
                    + "change its GoodbNamingConvention."
            )
        );
    }

    // The lines name the files, in the same order.
    private static void CheckNames(
        MigrationLock read,
        List<NumberedMigration> files,
        List<DiagnosticInfo> diagnostics
    )
    {
        var listed = new HashSet<MigrationName>(read.Entries.Select(x => x.Name));
        var present = new HashSet<MigrationName>(files.Select(x => x.FileName.Name));
        var unlisted = files.Where(x => !listed.Contains(x.FileName.Name)).ToList();
        var fileless = read.Entries.Where(x => !present.Contains(x.Name)).ToList();

        diagnostics.AddRange(
            unlisted.Select(x =>
                Mismatch(
                    read.End,
                    $"{MigrationLock.FileName} does not list {x.FileName.Label}. {RebaseOrLock}"
                )
            )
        );

        diagnostics.AddRange(
            fileless.Select(x =>
                Mismatch(
                    x.Location,
                    $"{MigrationLock.FileName} lists '{x.Name}', which no file has. {RebaseOrLock}"
                )
            )
        );

        if (unlisted.Count == 0 && fileless.Count == 0)
        {
            CheckSequence(read, files, diagnostics);
        }
    }

    // Of lines and files that have the same names.
    private static void CheckSequence(
        MigrationLock read,
        List<NumberedMigration> files,
        List<DiagnosticInfo> diagnostics
    )
    {
        var moved = files
            .Zip(read.Entries, (file, entry) => (file, entry))
            .FirstOrDefault(x => x.file.FileName.Name != x.entry.Name);

        if (moved.entry is null)
        {
            return;
        }

        diagnostics.Add(
            Mismatch(
                moved.entry.Location,
                $"{MigrationLock.FileName} lists '{moved.entry.Name}' where {moved.file.FileName.Label} is. "
                    + RebaseOrLock
            )
        );
    }

    // A hash that is stale is only a warning.
    private static void CheckHashes(
        MigrationLock read,
        List<NumberedMigration> files,
        List<DiagnosticInfo> diagnostics
    )
    {
        var listed = read.Entries.ToDictionary(x => x.Name);

        foreach (var file in files)
        {
            if (
                listed.TryGetValue(file.FileName.Name, out var entry)
                && entry.Hash != MigrationHash.Of(file.Text)
            )
            {
                diagnostics.Add(
                    new DiagnosticInfo(
                        DiagnosticDescriptors.StaleMigrationHash,
                        entry.Location,
                        new EquatableArray<string>([file.FileName.Label])
                    )
                );
            }
        }
    }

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
