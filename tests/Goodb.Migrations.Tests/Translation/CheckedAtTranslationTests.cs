using System;
using System.Linq;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Files;
using Goodb.SourceGeneration.Migrations.Files;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.Tests.Translation;

/// <summary>The SQL that a migration has for <c>@checked_at(commit)</c> (097).</summary>
public sealed class CheckedAtTranslationTests
{
    private const string AllAtOnce = "SET CONSTRAINTS ALL IMMEDIATE";
    private const string AllAtCommit = "SET CONSTRAINTS ALL DEFERRED";

    private const string AtOnce = """
        create module app
        create entity Team { id: Int @primary }
        create entity Player { id: Int @primary; team: Team }
        """;

    private const string AtCommit = """
        create module app
        create entity Team { id: Int @primary }
        create entity Player { id: Int @primary; team: Team @checked_at(commit) }
        """;

    private const string Rows = """
        module app
        insert Player p { p.id = 10; p.team.id = 1 }
        insert Team t { t.id = 1 }
        alter entity Player { add name: String? }
        alter entity Player { add nickname: String? }
        insert Player p { p.id = 20; p.team.id = 2 }
        insert Team t { t.id = 2 }
        """;

    [Test]
    public async Task PostgreSql_alters_the_key_where_only_its_time_changes()
    {
        const string change = """
            module app
            alter entity Player { alter team: Team @checked_at(commit) }
            """;

        var migration = PrepareDirectory(
            PostgreSqlMigrationDatabase.Instance,
            AtOnce,
            change
        ).InFileOrder.Migrations[^1];

        var sql = string.Join('\n', migration.Statements.Select(x => x.Sql));

        await Assert.That(migration.Drops).IsEmpty();
        await Assert.That(migration.Unwritable).IsNull();
        await Assert.That(sql).Contains("ALTER CONSTRAINT").And.Contains("INITIALLY DEFERRED");
        await Assert.That(sql).DoesNotContain("SET CONSTRAINTS");
    }

    // PostgreSQL alters no table that a foreign key has still to check.
    [Test]
    public async Task PostgreSql_checks_the_rows_before_it_alters_a_table_and_waits_again_after_it()
    {
        await Assert
            .That(StepsOf(StatementsOf(AtCommit, Rows)))
            .IsEquivalentTo(
                ["INSERT", "INSERT", AllAtOnce, "ALTER", "ALTER", AllAtCommit, "INSERT", "INSERT"],
                TUnit.Assertions.Enums.CollectionOrdering.Matching
            );
    }

    // The guide says so: which changes alter a table that is there is not looked at.
    [Test]
    public async Task PostgreSql_checks_the_rows_before_a_new_entity_too()
    {
        const string between = """
            module app
            insert Player p { p.id = 10; p.team.id = 1 }
            create entity Log { id: Int @primary }
            insert Team t { t.id = 1 }
            """;

        await Assert
            .That(StepsOf(StatementsOf(AtCommit, between)))
            .IsEquivalentTo(
                ["INSERT", AllAtOnce, "CREATE", AllAtCommit, "INSERT"],
                TUnit.Assertions.Enums.CollectionOrdering.Matching
            );
    }

    // What a block says of the time holds until the end of the transaction, and is not known.
    [Test]
    public async Task PostgreSql_has_the_rows_after_a_block_wait_again()
    {
        const string blocks = """
            module app
            insert Player p { p.id = 10; p.team.id = 1 }
            postgres::sql { SELECT 1; }
            postgres::sql { SELECT 2; }
            insert Team t { t.id = 1 }
            insert Team t { t.id = 2 }
            alter entity Player { add name: String? }
            """;

        await Assert
            .That(StepsOf(StatementsOf(AtCommit, blocks)))
            .IsEquivalentTo(
                ["INSERT", "SELECT", "SELECT", AllAtCommit, "INSERT", "INSERT", AllAtOnce, "ALTER"],
                TUnit.Assertions.Enums.CollectionOrdering.Matching
            );
    }

    [Test]
    public async Task PostgreSql_sets_no_time_for_a_block_of_Sqlite()
    {
        const string blocks = """
            module app
            insert Team t { t.id = 1 }
            alter entity Player { add name: String? }
            sqlite::sql { SELECT 1; }
            alter entity Player { add nickname: String? }
            """;

        await Assert
            .That(StepsOf(StatementsOf(AtCommit, blocks)))
            .IsEquivalentTo(
                ["INSERT", AllAtOnce, "ALTER", "ALTER"],
                TUnit.Assertions.Enums.CollectionOrdering.Matching
            );
    }

    [Test]
    public async Task A_schema_without_such_a_key_has_no_statement_more()
    {
        var statements = StatementsOf(AtOnce, Rows);

        await Assert.That(string.Join('\n', statements)).DoesNotContain("SET CONSTRAINTS");
        await Assert.That(statements).Count().IsEqualTo(6);
    }

    [Test]
    public async Task Sqlite_adds_such_a_reference_in_place_and_writes_the_table_again_for_a_change()
    {
        const string added = """
            module app
            alter entity Player { add former: Team? @checked_at(commit) }
            """;

        const string changed = """
            module app
            alter entity Player { alter team: Team @checked_at(commit) }
            """;

        var database = SqliteMigrationDatabase.Instance;

        var inPlace = MigrationScript.Write(
            PrepareDirectory(database, AtOnce, added).Sequence,
            "1",
            from: 2
        );

        var again = MigrationScript.Write(
            PrepareDirectory(database, AtOnce, changed).Sequence,
            "1",
            from: 2
        );

        await Assert.That(inPlace.Refusal).IsNull();

        await Assert
            .That(inPlace.Script!)
            .Contains("REFERENCES \"app.team\" (\"id\") DEFERRABLE INITIALLY DEFERRED");

        await Assert.That(inPlace.Script!).DoesNotContain("SET CONSTRAINTS");
        await Assert.That(again.Refusal?.Code).IsEqualTo("ORM243");
    }

    // Each statement by its verb, but for those that say when the keys are checked.
    private static IEnumerable<string> StepsOf(IEnumerable<string> statements) =>
        statements.Select(x =>
            x.StartsWith("SET CONSTRAINTS", StringComparison.Ordinal)
                ? x.TrimEnd(';')
                : x.Trim().Split(' ')[0]
        );

    private static string[] StatementsOf(params string[] texts) =>
        [
            .. PrepareDirectory(PostgreSqlMigrationDatabase.Instance, texts)
                .InFileOrder.Migrations[^1]
                .Statements.Select(x => x.Sql),
        ];

    private static PreparedDirectory PrepareDirectory(
        IMigrationDatabase database,
        params string[] texts
    )
    {
        var reading = ReadDirectory(texts);

        if (reading.Directory is null)
        {
            throw new InvalidOperationException(
                string.Join("\n", reading.Diagnostics.Select(x => x.Message))
            );
        }

        return PreparedDirectory.Of(reading.Directory, database);
    }

    private static DirectoryReading ReadDirectory(params string[] texts)
    {
        var lines = texts.Select(
            (text, index) => $"m{index + 1} {MigrationHash.Of(text).Value} 1\n"
        );

        var files = texts
            .Select(
                (text, index) =>
                    new MigrationDirectoryFile($"migrations/{index + 1:D4}_m{index + 1}.goml", text)
            )
            .Append(
                new MigrationDirectoryFile(
                    "migrations/migrations.lock",
                    "goodb-migrations 1 naming=snake_case\n" + string.Concat(lines)
                )
            )
            .ToList();

        return ReadableDirectory.From(files);
    }
}
