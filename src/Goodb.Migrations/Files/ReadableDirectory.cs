using System.Globalization;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Files;

/// <summary>What reading a directory of migrations gave.</summary>
/// <param name="Directory">
/// The directory, or null while something is wrong with its files. A <c>todo</c> does not withhold it, so that it can
/// still be looked at; nothing of it then runs.
/// </param>
/// <param name="Diagnostics">What is wrong, and what is warned about.</param>
internal sealed record DirectoryReading(
    ReadableDirectory? Directory,
    IReadOnlyList<DiagnosticInfo> Diagnostics
);

/// <summary>
/// The migrations of a directory, read, which replay into a schema. It says nothing of any database: what runs on one is
/// known once the directory is prepared for it.
/// </summary>
internal sealed class ReadableDirectory
{
    private ReadableDirectory(
        IReadOnlyList<MigrationDirectoryFile> given,
        ReplayedDirectory replayed
    )
    {
        Given = given;
        Files = replayed.Migrations;
        Convention = replayed.Convention;
        Replayed = replayed.Replay;
        Target = replayed.Target;

        IsUndecided = replayed.Diagnostics.Any(x =>
            x.Descriptor == DiagnosticDescriptors.UndecidedChange
        );
    }

    /// <summary>The files as they were given, the lock among them.</summary>
    public IReadOnlyList<MigrationDirectoryFile> Given { get; }

    /// <summary>In the order of their numbers.</summary>
    public IReadOnlyList<ReadMigration> Files { get; }

    public NamingConvention Convention { get; }

    /// <summary>One database alone when only it can hold what the files declare (077, 095).</summary>
    public TargetDatabase Target { get; }

    /// <summary>The replay of the files in their order.</summary>
    public ReplayResult Replayed { get; }

    /// <summary>Whether a <c>todo</c> is left, while which nothing runs or is recorded.</summary>
    public bool IsUndecided { get; }

    /// <summary>Replays these migrations of the directory in this order.</summary>
    public ReplayResult Replay(IReadOnlyList<ReadMigration> order) =>
        MigrationReplay.Run([.. order.Select(x => x.File)], Convention, Target);

    /// <summary>The migration that a person names by its number, its name or its label; null when there is none.</summary>
    public ReadMigration? FileOf(string migration) =>
        Files.FirstOrDefault(x =>
            x.FileName.Name.Value == migration
            || x.FileName.Label == migration
            || (
                int.TryParse(
                    migration,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var number
                )
                && x.FileName.Number == number
            )
        );

    /// <summary>Reads the migrations and the lock of a directory on disk.</summary>
    public static DirectoryReading Read(
        string directory,
        TargetDatabase? target = null,
        bool isForSqlite = false
    ) => From(new MigrationDirectory(directory).Read(), target, isForSqlite);

    public static DirectoryReading From(
        IReadOnlyList<MigrationDirectoryFile> given,
        TargetDatabase? target = null,
        bool isForSqlite = false
    )
    {
        var replayed = ReplayedDirectory.Read(given, target: target, isForSqlite: isForSqlite);

        return replayed.Diagnostics.Any(x => x.IsErrorBesidesTodo)
            ? new DirectoryReading(null, replayed.Diagnostics)
            : new DirectoryReading(new ReadableDirectory(given, replayed), replayed.Diagnostics);
    }
}
