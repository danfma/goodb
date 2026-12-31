namespace Goodb.Migrations.Applying;

/// <summary>
/// Every migration of a directory, in the order of the files, which is what a script is written of. It is not what is
/// applied: it cannot replay the order of a database (see <see cref="PreparedDirectory"/>).
/// </summary>
internal sealed class MigrationSequence
{
    private MigrationSequence(
        IMigrationDatabase database,
        IReadOnlyList<PreparedMigration> migrations,
        ExternalDeclarations externals
    )
    {
        Database = database;
        Migrations = migrations;
        Externals = externals;
    }

    /// <summary>The kind of database that the statements of the migrations are for.</summary>
    public IMigrationDatabase Database { get; }

    public IReadOnlyList<PreparedMigration> Migrations { get; }

    /// <summary>What the migrations declare external, and when a database is asked for it.</summary>
    public ExternalDeclarations Externals { get; }

    /// <param name="database">The one that the statements were written for, which who calls answers for.</param>
    /// <param name="migrations">The migrations, in order.</param>
    /// <param name="externals">What they declare external; nothing when not given.</param>
    /// <exception cref="ArgumentException">The numbers do not go up, or a name appears twice.</exception>
    public static MigrationSequence Of(
        IMigrationDatabase database,
        IReadOnlyList<PreparedMigration> migrations,
        ExternalDeclarations? externals = null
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

        return new MigrationSequence(database, migrations, externals ?? ExternalDeclarations.None);
    }
}
