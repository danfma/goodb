using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Views;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Migrations that a test makes by hand, with no files, to apply them: the pending ones are those that the history does
/// not name, in their order. Only a test has these; what is applied otherwise is a <see cref="PreparedDirectory"/>,
/// which replays the order of a database before anything runs.
/// </summary>
internal sealed class HandMadeMigrations : IMigrationSource
{
    private HandMadeMigrations(MigrationSequence sequence) => Sequence = sequence;

    public MigrationSequence Sequence { get; }

    public static HandMadeMigrations Of(IReadOnlyList<PreparedMigration> migrations) =>
        new(MigrationSequence.Of(PostgreSqlMigrationDatabase.Instance, migrations));

    public static HandMadeMigrations Of(MigrationSequence sequence) => new(sequence);

    // Made by hand, they declare no entity.
    public IReadOnlyList<PhysicalTable> ExternalTablesBefore(
        IReadOnlyList<PreparedMigration> pending
    ) => [];

    public IReadOnlyList<PhysicalTable> TablesAfter(IReadOnlyList<MigrationName> applied) => [];

    public IReadOnlyList<ResolvedView> ViewsAfter(IReadOnlyList<MigrationName> applied) => [];

    public IReadOnlySet<(string Entity, string Column)> KeptColumnsAfter(
        IReadOnlyList<MigrationName> applied
    ) => new HashSet<(string Entity, string Column)>();

    public PendingMigrations PendingAfter(IReadOnlyList<HistoryRecord> records)
    {
        var recorded = records.Select(x => x.Name).ToHashSet();

        return new PendingMigrations(
            [.. Sequence.Migrations.Where(x => !recorded.Contains(x.File.Name))],
            null,
            []
        );
    }
}
