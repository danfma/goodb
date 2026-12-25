namespace Goodb.Migrations.Applying;

/// <summary>Every migration of a directory, in the order of the files.</summary>
internal sealed class MigrationSequence : IMigrationSource
{
    private MigrationSequence(IReadOnlyList<PreparedMigration> migrations) =>
        Migrations = migrations;

    public IReadOnlyList<PreparedMigration> Migrations { get; }

    MigrationSequence IMigrationSource.Sequence => this;

    // Without the files of the migrations, the order of a database cannot be replayed.
    PendingMigrations IMigrationSource.PendingAfter(IReadOnlyList<HistoryRecord> records)
    {
        var recorded = records.Select(x => x.Name).ToHashSet();

        return new PendingMigrations(
            [.. Migrations.Where(x => !recorded.Contains(x.File.Name))],
            null,
            []
        );
    }

    /// <exception cref="ArgumentException">The numbers do not go up, or a name appears twice.</exception>
    public static MigrationSequence Of(IReadOnlyList<PreparedMigration> migrations)
    {
        var goUp = migrations
            .Zip(migrations.Skip(1))
            .All(x => x.First.File.Number < x.Second.File.Number);

        var names = migrations.Select(x => x.File.Name.Value).Distinct(StringComparer.Ordinal);

        if (!goUp || names.Count() != migrations.Count)
        {
            throw new ArgumentException("The migrations are not in order, or two have one name.");
        }

        return new MigrationSequence(migrations);
    }
}
