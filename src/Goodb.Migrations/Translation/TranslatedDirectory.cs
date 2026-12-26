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
/// <param name="Directory">
/// The directory, or null while something is wrong with its files. A <c>todo</c> does not withhold it, so that it can
/// still be looked at; nothing of it then runs.
/// </param>
/// <param name="Diagnostics">What is wrong, and what is warned about.</param>
internal sealed record DirectoryReading(
    TranslatedDirectory? Directory,
    IReadOnlyList<DiagnosticInfo> Diagnostics
);

/// <summary>The migrations of a directory, which replay into a schema, with the SQL of each.</summary>
internal sealed class TranslatedDirectory : IMigrationSource
{
    private readonly IChangeWriter _writer;

    private TranslatedDirectory(
        IReadOnlyList<ReadMigration> files,
        NamingConvention convention,
        OrderedReplay inFileOrder,
        MigrationRefusal? undecided,
        IChangeWriter writer
    )
    {
        _writer = writer;
        Undecided = undecided;
        Files = files;
        Convention = convention;
        InFileOrder = inFileOrder;
    }

    /// <summary>In the order of their numbers.</summary>
    public IReadOnlyList<ReadMigration> Files { get; }

    public NamingConvention Convention { get; }

    /// <summary>Why nothing of the directory runs or is recorded while a <c>todo</c> is left, or null.</summary>
    public MigrationRefusal? Undecided { get; }

    public OrderedReplay InFileOrder { get; }

    /// <summary>Every migration of the directory, as what runs, in the order of the files.</summary>
    public MigrationSequence Sequence => MigrationSequence.Of(InFileOrder.Migrations);

    /// <summary>Reads the migrations and the lock of a directory on disk.</summary>
    /// <param name="directory">The directory.</param>
    /// <param name="writer">Writes the SQL of the database that the migrations are for.</param>
    public static DirectoryReading Read(string directory, IChangeWriter writer) =>
        From(new MigrationDirectory(directory).Read(), writer);

    public static DirectoryReading From(
        IReadOnlyList<MigrationDirectoryFile> given,
        IChangeWriter writer
    )
    {
        var read = ReplayedDirectory.Read(given);

        if (read.Diagnostics.Any(KeepsFromReading))
        {
            return new DirectoryReading(null, read.Diagnostics);
        }

        var undecided = read.Diagnostics.Any(IsTodo)
            ? MigrationRefusal.Of(DiagnosticDescriptors.UndecidedChange)
            : null;

        var inFileOrder = Translated(
            read.Migrations,
            read.Replay,
            read.Convention,
            undecided,
            writer
        );

        var directory = new TranslatedDirectory(
            read.Migrations,
            read.Convention,
            inFileOrder,
            undecided,
            writer
        );

        return new DirectoryReading(directory, read.Diagnostics);
    }

    /// <summary>
    /// Replays these migrations of the directory in this order, which is that of a database when it got them in
    /// another one than the files have. Nothing runs when the replay is refused.
    /// </summary>
    public OrderedReplay Replay(IReadOnlyList<ReadMigration> order)
    {
        var replay = MigrationReplay.Run([.. order.Select(x => x.File)], Convention);

        return replay.Diagnostics.Any(KeepsFromReading)
            ? new OrderedReplay(replay, [])
            : Translated(order, replay, Convention, Undecided, _writer);
    }

    public PendingMigrations PendingAfter(IReadOnlyList<HistoryRecord> records) =>
        DatabaseOrder.Of(this, records);

    private static OrderedReplay Translated(
        IReadOnlyList<ReadMigration> order,
        ReplayResult replay,
        NamingConvention convention,
        MigrationRefusal? undecided,
        IChangeWriter writer
    )
    {
        var translated = MigrationTranslation.Of(
            [.. order.Select(x => x.File)],
            replay,
            convention
        );

        return new OrderedReplay(
            replay,
            [.. order.Zip(translated, (read, written) => Written(read, written, undecided, writer))]
        );
    }

    private static PreparedMigration Written(
        ReadMigration read,
        TranslatedMigration translated,
        MigrationRefusal? undecided,
        IChangeWriter writer
    )
    {
        var unwritable = undecided ?? NoSqlFor(read, translated);

        return PreparedMigration.From(
            read.FileName,
            read.Hash,
            translated.Changes,
            writer,
            read.File.WithoutTransaction,
            unwritable,
            [
                .. translated.Skipped.Select(x =>
                    $"{read.FileName.Label}.goqm({x}): this 'sql' block is for SQLite alone: nothing of it runs on PostgreSQL."
                ),
            ]
        );
    }

    private static MigrationRefusal? NoSqlFor(ReadMigration read, TranslatedMigration translated) =>
        translated.Problem is null
            ? null
            : MigrationRefusal.Of(
                DiagnosticDescriptors.NoSqlForDatabase,
                read.FileName.Label,
                translated.Problem
            );

    private static bool IsTodo(DiagnosticInfo problem) =>
        problem.Descriptor == DiagnosticDescriptors.UndecidedChange;

    private static bool KeepsFromReading(DiagnosticInfo problem) =>
        problem.IsError && !IsTodo(problem);
}
