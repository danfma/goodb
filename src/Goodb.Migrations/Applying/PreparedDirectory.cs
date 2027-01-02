using Goodb.Migrations.Files;
using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Views;

namespace Goodb.Migrations.Applying;

/// <summary>Migrations replayed in one order, and what the steps of that replay run on a database.</summary>
/// <param name="Replay">The replay.</param>
/// <param name="Migrations">Each migration, in that order; none when the replay is refused.</param>
internal sealed record OrderedReplay(
    ReplayResult Replay,
    IReadOnlyList<PreparedMigration> Migrations
);

/// <summary>
/// A directory of migrations prepared for a kind of database: each migration with the statements that run there. It is
/// what may be applied, for it knows the files, and so whether the order of a database still replays.
/// </summary>
internal sealed class PreparedDirectory : IMigrationSource
{
    private readonly Lazy<MigrationSequence> _sequence;

    private PreparedDirectory(ReadableDirectory directory, IMigrationDatabase database)
    {
        Database = database;
        Directory = directory;
        InFileOrder = Prepared(directory.Files, directory.Replayed);

        _sequence = new Lazy<MigrationSequence>(() =>
            MigrationSequence.Of(
                Database,
                InFileOrder.Migrations,
                ExternalDeclarations.Of(Directory, InFileOrder.Migrations, Translation)
            )
        );
    }

    /// <summary>The kind of database that its statements are for.</summary>
    public IMigrationDatabase Database { get; }

    public ReadableDirectory Directory { get; }

    public OrderedReplay InFileOrder { get; }

    /// <summary>What the database says of its tables.</summary>
    public IDatabaseTranslation Translation => Database.Translation;

    /// <summary>Why nothing of the directory runs or is recorded while a <c>todo</c> is left, or null.</summary>
    public MigrationRefusal? Undecided =>
        Directory.IsUndecided ? MigrationRefusal.Of(DiagnosticDescriptors.UndecidedChange) : null;

    /// <summary>Every migration of the directory, as what runs, in the order of the files.</summary>
    public MigrationSequence Sequence => _sequence.Value;

    /// <summary>
    /// Replays these migrations of the directory in this order, which is that of a database when it got them in
    /// another one than the files have. Nothing runs when the replay is refused.
    /// </summary>
    public OrderedReplay Replay(IReadOnlyList<ReadMigration> order)
    {
        var replay = Directory.Replay(order);

        return replay.Diagnostics.Any(x => x.IsErrorBesidesTodo)
            ? new OrderedReplay(replay, [])
            : Prepared(order, replay);
    }

    /// <summary>
    /// Why these migrations of the directory are not recorded: what <c>apply</c> refuses for what the files say; or null.
    /// </summary>
    public MigrationRefusal? RefusalOfRecording(
        IReadOnlyList<ReadMigration> recorded,
        HistorySchema historySchema
    )
    {
        var names = recorded.Select(x => x.FileName.Name).ToHashSet();

        return Undecided
            ?? historySchema.RefusalOf(Sequence.Migrations.Where(x => names.Contains(x.File.Name)));
    }

    public PendingMigrations PendingAfter(IReadOnlyList<HistoryRecord> records) =>
        DatabaseOrder.Of(this, records);

    public IReadOnlyList<PhysicalTable> TablesAfter(IReadOnlyList<MigrationName> applied)
    {
        var files = Directory.Files.ToDictionary(x => x.FileName.Name);
        var state = Directory.Replay([.. applied.Select(x => files[x])]).Final;
        var live = state.Identities.Select(x => x.Id).ToHashSet();

        return
        [
            .. PhysicalLowering
                .TablesOf(state, [], Directory.Convention, earlier: [])
                .Where(x => live.Contains(x.EntityId)),
        ];
    }

    public IReadOnlyList<PhysicalTable> ExternalTablesAfter(IReadOnlyList<MigrationName> applied)
    {
        var files = Directory.Files.ToDictionary(x => x.FileName.Name);
        var state = Directory.Replay([.. applied.Select(x => files[x])]).Final;

        return PhysicalLowering.ExternalTablesOf(state, Directory.Convention);
    }

    public IReadOnlyList<ResolvedView> ViewsAfter(IReadOnlyList<MigrationName> applied)
    {
        var files = Directory.Files.ToDictionary(x => x.FileName.Name);

        return ReplayedViewRules.ViewsOf(
            Directory.Replay([.. applied.Select(x => files[x])]).Final,
            Directory.Convention
        );
    }

    public IReadOnlySet<(string Entity, string Column)> KeptColumnsAfter(
        IReadOnlyList<MigrationName> applied
    )
    {
        var files = Directory.Files.ToDictionary(x => x.FileName.Name);
        var state = Directory.Replay([.. applied.Select(x => files[x])]).Final;

        return state
            .Columns.SelectMany(
                x => x.Parts,
                (column, part) => ($"{column.Module}.{column.Entity}", part.Column)
            )
            .ToHashSet();
    }

    private OrderedReplay Prepared(IReadOnlyList<ReadMigration> order, ReplayResult replay)
    {
        var translated = MigrationTranslation.Of(
            [.. order.Select(x => x.File)],
            replay,
            Directory.Convention,
            Translation
        );

        return new OrderedReplay(replay, [.. order.Zip(translated, Written)]);
    }

    private PreparedMigration Written(ReadMigration read, TranslatedMigration translated) =>
        PreparedMigration.From(
            read.FileName,
            read.Hash,
            translated.Changes,
            Database.Changes,
            read.File.WithoutTransaction,
            Undecided ?? NoSqlFor(read, translated.Problem),
            [
                .. translated.Skipped.Select(x =>
                    Translation.SkippedNote($"{read.FileName.FileName}({x})")
                ),
            ],
            unnamedCall: Undecided is null ? NoSqlFor(read, translated.UnnamedCall) : null,
            hasSchemas: !(
                Directory.Target.IsSqliteAlone() && Translation.Database == DatabaseName.Sqlite
            )
        );

    private static MigrationRefusal? NoSqlFor(ReadMigration read, string? problem) =>
        problem is null
            ? null
            : MigrationRefusal.Of(
                DiagnosticDescriptors.NoSqlForDatabase,
                read.FileName.Label,
                problem
            );

    public static PreparedDirectory Of(ReadableDirectory directory, IMigrationDatabase database) =>
        new(directory, database);
}
