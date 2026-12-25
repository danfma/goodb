using Goodb.Migrations.Applying;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Translation;

/// <summary>A migration of a directory, read.</summary>
internal sealed record ReadMigration(
    MigrationFileName FileName,
    MigrationHash Hash,
    MigrationFile File
);

/// <summary>A migration made into what runs on PostgreSQL.</summary>
/// <param name="Migration">What runs.</param>
/// <param name="Refusal">Why there is no SQL for it (<c>ORM243</c>), or null.</param>
/// <param name="Skipped">The lines of the <c>sql</c> blocks that name other databases alone.</param>
internal sealed record WrittenMigration(
    PreparedMigration Migration,
    MigrationRefusal? Refusal,
    IReadOnlyList<int> Skipped
);

/// <summary>Migrations replayed in one order, and the SQL that the steps of that replay give.</summary>
/// <param name="Replay">The replay.</param>
/// <param name="Migrations">Each migration, in that order; none when the replay is refused.</param>
internal sealed record OrderedReplay(
    ReplayResult Replay,
    IReadOnlyList<WrittenMigration> Migrations
);

/// <summary>What reading a directory of migrations gave.</summary>
/// <param name="Directory">The directory, or null while something is wrong with its files.</param>
/// <param name="Diagnostics">What is wrong, and what is warned about.</param>
internal sealed record DirectoryReading(
    ReplayedDirectory? Directory,
    IReadOnlyList<DiagnosticInfo> Diagnostics
);

/// <summary>The migrations of a directory, which replay into a schema.</summary>
internal sealed class ReplayedDirectory
{
    private ReplayedDirectory(
        IReadOnlyList<ReadMigration> files,
        NamingConvention convention,
        OrderedReplay inFileOrder
    )
    {
        Files = files;
        Convention = convention;
        InFileOrder = inFileOrder;
    }

    /// <summary>In the order of their numbers.</summary>
    public IReadOnlyList<ReadMigration> Files { get; }

    public NamingConvention Convention { get; }

    public OrderedReplay InFileOrder { get; }

    /// <summary>Every migration of the directory, as what runs, in the order of the files.</summary>
    public MigrationSequence Sequence =>
        MigrationSequence.Of([.. InFileOrder.Migrations.Select(x => x.Migration)]);

    /// <summary>Reads the migrations and the lock of a directory on disk.</summary>
    public static DirectoryReading Read(string directory)
    {
        var files = Directory.Exists(directory)
            ? Directory
                .EnumerateFiles(directory)
                .Where(MigrationDirectoryFile.IsOne)
                .Select(x => new MigrationDirectoryFile(
                    x.Replace('\\', '/'),
                    System.IO.File.ReadAllText(x)
                ))
                .ToList()
            : [];

        return From(files);
    }

    public static DirectoryReading From(IReadOnlyList<MigrationDirectoryFile> given)
    {
        var set = MigrationSet.Read(given);
        var diagnostics = set.Diagnostics.ToList();

        if (set.Replayable is not { } replayable)
        {
            var isEmpty = diagnostics.Count == 0 && set.Files.Count == 0;

            return new DirectoryReading(
                isEmpty ? Of([], NamingConvention.SnakeCase).Directory : null,
                diagnostics
            );
        }

        var files = replayable
            .Files.Select(x => new ReadMigration(
                x.FileName,
                MigrationHash.Of(x.Text),
                MigrationParser.Parse(x.Path, x.Text)
            ))
            .ToList();

        var (read, problems) = Of(files, replayable.Convention);
        diagnostics.AddRange(problems);

        var isWrong = diagnostics.Any(x =>
            x.Descriptor.DefaultSeverity == DiagnosticSeverity.Error
        );

        return new DirectoryReading(isWrong ? null : read, diagnostics);
    }

    /// <summary>
    /// Replays these migrations of the directory in this order, which is that of a database when it got them in
    /// another one than the files have.
    /// </summary>
    public OrderedReplay Replay(IReadOnlyList<ReadMigration> order) => Replay(order, Convention);

    private static (ReplayedDirectory? Directory, IReadOnlyList<DiagnosticInfo> Diagnostics) Of(
        IReadOnlyList<ReadMigration> files,
        NamingConvention convention
    )
    {
        var ordered = Replay(files, convention);

        return ordered.Replay.Diagnostics.Count > 0
            ? (null, ordered.Replay.Diagnostics)
            : (new ReplayedDirectory(files, convention, ordered), []);
    }

    private static OrderedReplay Replay(
        IReadOnlyList<ReadMigration> order,
        NamingConvention convention
    )
    {
        var parsed = order.Select(x => x.File).ToList();
        var replay = MigrationReplay.Run(parsed, convention);

        if (replay.Diagnostics.Count > 0)
        {
            return new OrderedReplay(replay, []);
        }

        var translated = MigrationTranslation.Of(parsed, replay, convention);

        return new OrderedReplay(replay, [.. order.Zip(translated, Written)]);
    }

    private static WrittenMigration Written(ReadMigration read, TranslatedMigration translated)
    {
        var migration = PreparedMigration.From(
            read.FileName,
            read.Hash,
            translated.Changes,
            read.File.WithoutTransaction
        );

        var refusal = translated.Problem is null
            ? null
            : MigrationRefusal.Of(
                DiagnosticDescriptors.NoSqlForDatabase,
                read.FileName.Label,
                translated.Problem
            );

        return new WrittenMigration(migration, refusal, translated.Skipped);
    }
}
