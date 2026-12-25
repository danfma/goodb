using Goodb.Migrations.Changes;
using Goodb.Migrations.Changes.PostgreSql;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Parsing.Migrations;

namespace Goodb.Migrations.Applying;

/// <summary>A migration made into what runs: its identity and its statements for PostgreSQL.</summary>
internal sealed class PreparedMigration
{
    private PreparedMigration(
        MigrationFileName file,
        MigrationHash hash,
        IReadOnlyList<ChangeSql> statements,
        bool runsInTransaction,
        IReadOnlyList<string> drops,
        IReadOnlyList<(string Schema, StatementSource Source)> schemas
    )
    {
        File = file;
        Hash = hash;
        Statements = statements;
        RunsInTransaction = runsInTransaction;
        Drops = drops;
        Schemas = schemas;
    }

    /// <summary>Why there is no SQL for it on this database (<c>ORM243</c>), or null.</summary>
    public MigrationRefusal? Unwritable { get; private init; }

    /// <summary>What is said when it runs: what of it does not run on this database.</summary>
    public IReadOnlyList<string> Notes { get; private init; } = [];

    public MigrationFileName File { get; }

    /// <summary>The hash of the file, which with the name is its identity.</summary>
    public MigrationHash Hash { get; }

    public IReadOnlyList<ChangeSql> Statements { get; }

    /// <summary>False for a migration that starts with <c>without transaction</c>.</summary>
    public bool RunsInTransaction { get; }

    /// <summary>What it deletes, with its data.</summary>
    public IReadOnlyList<string> Drops { get; }

    /// <summary>The database schemas that its changes name, each with the statement that names it.</summary>
    public IReadOnlyList<(string Schema, StatementSource Source)> Schemas { get; }

    /// <summary>The SQL as the history keeps it.</summary>
    public string Sql => string.Join('\n', Statements.Select(x => x.Terminated));

    /// <exception cref="ArgumentException">
    /// Without a transaction, a change that is not a <c>sql</c> block of one statement (<c>ORM247</c>).
    /// </exception>
    public static PreparedMigration From(
        MigrationFileName file,
        MigrationHash hash,
        IReadOnlyList<SourcedChange> changes,
        bool withoutTransaction = false,
        MigrationRefusal? unwritable = null,
        IReadOnlyList<string>? notes = null
    )
    {
        var isKeptWhole = changes.All(x =>
            x.Change is RunSql sql && sql.StatementsFor(SqlDialects.PostgreSql).Count <= 1
        );

        if (withoutTransaction && !isKeptWhole)
        {
            throw new ArgumentException(
                $"{file.Label} runs without a transaction: it takes 'sql' blocks of one statement only."
            );
        }

        return new PreparedMigration(
            file,
            hash,
            PostgreSqlChangeSql.Write(changes),
            !withoutTransaction,
            [.. changes.Select(x => x.Change.Deletes).OfType<string>()],
            [.. changes.SelectMany(x => x.Change.Schemas.Select(y => (y, x.Source)))]
        )
        {
            Unwritable = unwritable,
            Notes = notes ?? [],
        };
    }
}
