namespace Goodb.Migrations.Applying;

/// <summary>
/// Every migration of a directory, in the order of the files, which is what a script is written of. It is not what is
/// applied: it cannot replay the order of a database (see <see cref="PreparedDirectory"/>).
/// </summary>
internal sealed class MigrationSequence
{
    private MigrationSequence(
        IMigrationDatabase database,
        IReadOnlyList<PreparedMigration> migrations
    )
    {
        Database = database;
        Migrations = migrations;
    }

    /// <summary>The kind of database that the statements of the migrations are for.</summary>
    public IMigrationDatabase Database { get; }

    public IReadOnlyList<PreparedMigration> Migrations { get; }

    /// <param name="database">The one that the statements were written for, which who calls answers for.</param>
    /// <param name="migrations">The migrations, in order.</param>
    /// <exception cref="ArgumentException">The numbers do not go up, or a name appears twice.</exception>
    public static MigrationSequence Of(
        IMigrationDatabase database,
        IReadOnlyList<PreparedMigration> migrations
    )
    {
        var goUp = migrations
            .Zip(migrations.Skip(1))
            .All(x => x.First.File.Number < x.Second.File.Number);

        var names = migrations.Select(x => x.File.Name.Value).Distinct(StringComparer.Ordinal);

        if (!goUp || names.Count() != migrations.Count)
        {
            throw new ArgumentException("The migrations are not in order, or two have one name.");
        }

        return new MigrationSequence(database, migrations);
    }
}
