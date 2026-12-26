using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;

namespace Goodb.SourceGeneration.Migrations.Files;

/// <summary>Migrations that can be replayed: all of a directory, in order, in versions of the language that this reads.</summary>
/// <param name="Files">The migrations, numbered 1, 2, 3 with no name twice.</param>
/// <param name="Convention">The naming convention that they were written under.</param>
internal sealed record ReplayableMigrations(
    EquatableArray<NumberedMigration> Files,
    NamingConvention Convention
);

/// <summary>
/// The migrations of a directory in order, with what their names, their numbers and the lock show without reading a
/// statement (specs/031). The paths and texts are given: an analyzer does not read the disk.
/// </summary>
/// <param name="Files">The migrations by number; a file whose name gives none is left out.</param>
/// <param name="Lock">The lock, when there is one that reads.</param>
/// <param name="Replayable">
/// What a replay starts from; null while the order of the files, the version of their language or their naming
/// convention is not known. The rest of what <paramref name="Diagnostics"/> may say does not change what the files mean.
/// </param>
/// <param name="Diagnostics"><c>ORM231</c> to <c>ORM235</c> and <c>ORM248</c>.</param>
internal sealed record MigrationSet(
    EquatableArray<NumberedMigration> Files,
    MigrationLock? Lock,
    ReplayableMigrations? Replayable,
    EquatableArray<DiagnosticInfo> Diagnostics
)
{
    private const string Rebase = "Run 'goodb migration rebase'.";

    /// <summary>
    /// The files that come after all those of the lock and have no line in it, as one written by hand has none:
    /// <c>goodb migration lock</c> adds them. Empty when the lock and the directory disagree in more than that.
    /// </summary>
    public EquatableArray<NumberedMigration> Added { get; init; } = new([]);

    /// <summary>
    /// What is wrong with migrations that were written under another naming convention than <paramref name="convention"/>,
    /// that of the project; null when nothing is. A directory alone does not know the one of its project.
    /// </summary>
    public DiagnosticInfo? ConventionProblem(NamingConvention convention)
    {
        if (
            Lock is null
            || Lock.Convention == convention
            || (Files.Count == 0 && Lock.Entries.Count == 0)
        )
        {
            return null;
        }

        return Mismatch(
            StartOf(Lock.Path),
            $"The migrations were written under the naming convention {NamingConventions.Written(Lock.Convention)} "
                + $"and the project has {NamingConventions.Written(convention)}. A project with migrations cannot "
                + "change its GoodbNamingConvention."
        );
    }

    /// <summary>
    /// Reads <paramref name="given"/>, in any order. A path that is given twice is one file, and what is neither a migration
    /// nor a lock is not looked at.
    /// </summary>
    public static MigrationSet Read(IEnumerable<MigrationDirectoryFile> given)
    {
        var distinct = given
            .GroupBy(x => x.Path, StringComparer.Ordinal)
            .Select(x => x.First())
            .OrderBy(x => x.Path, StringComparer.Ordinal)
            .ToList();

        var migrations = distinct
            .Where(x => MigrationDirectoryFile.IsMigrationOfEitherExtension(x.Path))
            .ToList();

        var locks = distinct.Where(x => MigrationDirectoryFile.IsLock(x.Path)).ToList();
        var named = NumberedMigrations.Of(migrations);
        var numbered = named.Files;
        var diagnostics = named.Unnamed.ToList();

        diagnostics.AddRange(NumberedMigrations.SharingNumbers(numbered, Rebase));

        // A file without a number may be the one that a gap misses.
        if (numbered.Count == migrations.Count)
        {
            CheckGaps(numbered, diagnostics);
        }

        diagnostics.AddRange(named.RepeatedNames());
        var isInOrder = diagnostics.Count == 0;
        var files = new EquatableArray<NumberedMigration>([.. numbered]);
        var read = TheLock(migrations, locks, diagnostics);

        var added = read is not null && isInOrder ? AddedTo(read, numbered) : [];

        if (read is not null && isInOrder)
        {
            CheckNames(read, numbered, added, diagnostics);
            CheckHashes(read, numbered, diagnostics);
        }

        return new MigrationSet(
            files,
            read,
            read is not null && isInOrder ? new ReplayableMigrations(files, read.Convention) : null,
            new EquatableArray<DiagnosticInfo>([.. diagnostics])
        )
        {
            Added = new EquatableArray<NumberedMigration>([.. added]),
        };
    }

    private static IReadOnlyList<NumberedMigration> AddedTo(
        MigrationLock read,
        IReadOnlyList<NumberedMigration> files
    )
    {
        var listed = read.Entries.Select(x => x.Name);
        var first = files.Take(read.Entries.Count).Select(x => x.FileName.Name);

        return first.SequenceEqual(listed) ? [.. files.Skip(read.Entries.Count)] : [];
    }

    // The one lock of the directory, read; null, with what says why, when there is none that reads.
    private static MigrationLock? TheLock(
        List<MigrationDirectoryFile> migrations,
        List<MigrationDirectoryFile> locks,
        List<DiagnosticInfo> diagnostics
    )
    {
        if (locks.Count > 1)
        {
            diagnostics.AddRange(
                locks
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

        if (locks.Count == 0)
        {
            ReportMissingLock(migrations, diagnostics);

            return null;
        }

        var reading = MigrationLock.Read(locks[0].Path, locks[0].Text);
        diagnostics.AddRange(reading.Diagnostics);

        return reading.Lock;
    }

    private static void ReportMissingLock(
        List<MigrationDirectoryFile> migrations,
        List<DiagnosticInfo> diagnostics
    )
    {
        if (migrations.Count == 0)
        {
            return;
        }

        diagnostics.Add(
            Mismatch(
                StartOf(migrations[0].Path),
                $"There is no {MigrationLock.FileName} beside the migrations. Restore the file from version control."
            )
        );
    }

    // The numbers are 1, 2, 3.
    private static void CheckGaps(
        IReadOnlyList<NumberedMigration> files,
        List<DiagnosticInfo> diagnostics
    )
    {
        NumberedMigration? previous = null;

        foreach (var file in files)
        {
            var number = file.FileName.Number;
            var last = previous?.FileName.Number ?? 0;

            if (number > last + 1)
            {
                diagnostics.Add(
                    Report(
                        DiagnosticDescriptors.MissingMigrationNumber,
                        file,
                        Text(last + 1),
                        previous is null
                            ? $"{file.FileName.Label} is the first"
                            : $"{previous.FileName.Label} is followed by {file.FileName.Label}"
                    )
                );
            }

            previous = file;
        }
    }

    // The lines name the files, in the same order.
    private static void CheckNames(
        MigrationLock read,
        IReadOnlyList<NumberedMigration> files,
        IReadOnlyList<NumberedMigration> added,
        List<DiagnosticInfo> diagnostics
    )
    {
        var remedy = added.Count > 0 ? "Run 'goodb migration lock' to add it." : Rebase;
        var listed = new HashSet<MigrationName>(read.Entries.Select(x => x.Name));
        var present = new HashSet<MigrationName>(files.Select(x => x.FileName.Name));
        var unlisted = files.Where(x => !listed.Contains(x.FileName.Name)).ToList();
        var fileless = read.Entries.Where(x => !present.Contains(x.Name)).ToList();

        diagnostics.AddRange(
            unlisted.Select(x =>
                Mismatch(
                    read.End,
                    $"{MigrationLock.FileName} does not list {x.FileName.Label}. {remedy}"
                )
            )
        );

        diagnostics.AddRange(
            fileless.Select(x =>
                Mismatch(
                    x.Location,
                    $"{MigrationLock.FileName} lists '{x.Name}', which no file has. {Rebase}"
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
        IReadOnlyList<NumberedMigration> files,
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
                    + Rebase
            )
        );
    }

    // A hash that is stale is only a warning.
    private static void CheckHashes(
        MigrationLock read,
        IReadOnlyList<NumberedMigration> files,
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
