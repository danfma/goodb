using Goodb.Migrations.Applying;
using Goodb.Migrations.Files;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Translation;

/// <summary>Migrations replayed in one order, and the SQL that the steps of that replay give.</summary>
/// <param name="Replay">The replay.</param>
/// <param name="Migrations">Each migration, in that order; none when the replay is refused.</param>
internal sealed record OrderedReplay(
    ReplayResult Replay,
    IReadOnlyList<PreparedMigration> Migrations
);

/// <summary>What reading a directory of migrations gave.</summary>
/// <param name="Directory">The directory, or null while something is wrong with its files.</param>
/// <param name="Diagnostics">What is wrong, and what is warned about.</param>
internal sealed record DirectoryReading(
    TranslatedDirectory? Directory,
    IReadOnlyList<DiagnosticInfo> Diagnostics
);

/// <summary>The migrations of a directory, which replay into a schema, with the SQL of each.</summary>
internal sealed class TranslatedDirectory : IMigrationSource
{
    private TranslatedDirectory(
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
    public MigrationSequence Sequence => MigrationSequence.Of(InFileOrder.Migrations);

    /// <summary>Reads the migrations and the lock of a directory on disk.</summary>
    public static DirectoryReading Read(string directory) =>
        From(new MigrationDirectory(directory).Read());

    public static DirectoryReading From(IReadOnlyList<MigrationDirectoryFile> given)
    {
        var read = ReplayedDirectory.Read(given);

        if (read.Diagnostics.Any(x => x.IsError))
        {
            return new DirectoryReading(null, read.Diagnostics);
        }

        var inFileOrder = Translated(read.Migrations, read.Replay, read.Convention);
        var directory = new TranslatedDirectory(read.Migrations, read.Convention, inFileOrder);

        return new DirectoryReading(directory, read.Diagnostics);
    }

    /// <summary>
    /// Replays these migrations of the directory in this order, which is that of a database when it got them in
    /// another one than the files have. Nothing runs when the replay is refused.
    /// </summary>
    public OrderedReplay Replay(IReadOnlyList<ReadMigration> order)
    {
        var replaying = Replaying.Of(order.Select(x => x.File), Convention);

        return replaying.Diagnostics.Count > 0
            ? new OrderedReplay(replaying.Replay with { Diagnostics = replaying.Diagnostics }, [])
            : Translated(order, replaying.Replay, Convention);
    }

    public PendingMigrations PendingAfter(IReadOnlyList<HistoryRecord> records) =>
        DatabaseOrder.Of(this, records);

    private static OrderedReplay Translated(
        IReadOnlyList<ReadMigration> order,
        ReplayResult replay,
        NamingConvention convention
    )
    {
        var translated = MigrationTranslation.Of(
            [.. order.Select(x => x.File)],
            replay,
            convention
        );

        return new OrderedReplay(replay, [.. order.Zip(translated, Written)]);
    }

    private static PreparedMigration Written(ReadMigration read, TranslatedMigration translated)
    {
        var unwritable = translated.Problem is null
            ? null
            : MigrationRefusal.Of(
                DiagnosticDescriptors.NoSqlForDatabase,
                read.FileName.Label,
                translated.Problem
            );

        return PreparedMigration.From(
            read.FileName,
            read.Hash,
            translated.Changes,
            read.File.WithoutTransaction,
            unwritable,
            [
                .. translated.Skipped.Select(x =>
                    $"{read.FileName.Label}.goqm({x}): this 'sql' block is for SQLite alone: nothing of it runs on PostgreSQL."
                ),
            ]
        );
    }
}
