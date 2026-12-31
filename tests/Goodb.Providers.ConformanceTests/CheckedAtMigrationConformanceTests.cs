using System.Text.RegularExpressions;
using Goodb.Abstractions.Providers;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Files;
using Goodb.Migrations.Recording;
using Goodb.Migrations.Status;
using Goodb.Provider.PostgreSql;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Migrations of a foreign key that is checked at the end of the transaction (097): what <c>apply</c>, <c>script</c>,
/// <c>baseline</c> and <c>status</c> do with <c>@checked_at(commit)</c>, on both databases.
/// </summary>
public sealed class CheckedAtMigrationConformanceTests
{
    private const string AtOnce = """
        create module app
        create entity Team { id: Int @primary; name: String }
        create entity Player { id: Int @primary; team: Team }
        """;

    private const string AtCommit = """
        module app
        alter entity Player { alter team: Team @checked_at(commit) }
        """;

    private const string BackToAtOnce = """
        module app
        alter entity Player { alter team: Team }
        """;

    private const string Declared = """
        create module app
        create entity Team { id: Int @primary; name: String }
        create entity Player { id: Int @primary; team: Team @checked_at(commit) }
        """;

    private const string Mutual = """
        create module app
        create entity Team { id: Int @primary; captain: Player @checked_at(commit) }
        create entity Player { id: Int @primary; team: Team }
        """;

    private const string RowsAndThenTables = """
        module app
        insert Team t { t.id = 1; t.captain.id = 10 }
        insert Player p { p.id = 10; p.team.id = 1 }
        alter entity Team { add name: String? }
        insert Team t { t.id = 2; t.captain.id = 20 }
        insert Player p { p.id = 20; p.team.id = 2 }
        """;

    private const string IsDeferred =
        "SELECT conname || ' ' || condeferred FROM pg_constraint WHERE contype = 'f' ORDER BY conname";

    private const string DefinitionOfKey =
        "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE contype = 'f'";

    private static readonly string[] PostgreSqlTables =
    [
        "CREATE SCHEMA app",
        "CREATE TABLE app.team (id integer PRIMARY KEY, name text NOT NULL)",
    ];

    private static readonly string[] SqliteTables =
    [
        "CREATE TABLE \"app.team\" (id INTEGER NOT NULL PRIMARY KEY, name TEXT NOT NULL)",
    ];

    private static IMigrationDatabase PostgreSql => PostgreSqlMigrationDatabase.Instance;

    private static IMigrationDatabase Sqlite => SqliteMigrationDatabase.Instance;

    [Test]
    public async Task PostgreSql_takes_the_other_time_and_gives_it_back()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await AppliesAsync(database, AtOnce);
        await database.ExecuteAsync("INSERT INTO app.team VALUES (1, 'Reds')");
        await database.ExecuteAsync("INSERT INTO app.player VALUES (10, 1)");

        await AppliesAsync(database, AtOnce, AtCommit);

        await Assert
            .That(await database.RowsAsync(IsDeferred))
            .IsEquivalentTo(["player_team_id_fkey true"]);

        await AssertAgreesAsync(PostgreSql, database.DataSource, AtOnce, AtCommit);

        await AppliesAsync(database, AtOnce, AtCommit, BackToAtOnce);

        await Assert
            .That(await database.RowsAsync(IsDeferred))
            .IsEquivalentTo(["player_team_id_fkey false"]);

        await AssertAgreesAsync(PostgreSql, database.DataSource, AtOnce, AtCommit, BackToAtOnce);

        await Assert
            .That(await database.RowsAsync("SELECT id || ' ' || team_id FROM app.player"))
            .IsEquivalentTo(["10 1"]);
    }

    [Test]
    public async Task Sqlite_takes_the_other_time_and_gives_it_back()
    {
        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(AtOnce);
        await database.ExecuteAsync("INSERT INTO \"app.team\" VALUES (1, 'Reds')");
        await database.ExecuteAsync("INSERT INTO \"app.player\" VALUES (10, 1)");

        await database.AppliesAsync(AtOnce, AtCommit);

        await Assert
            .That(await database.TableSqlAsync("app.player"))
            .Contains("DEFERRABLE INITIALLY DEFERRED");

        await AssertAgreesAsync(Sqlite, database.DataSource, AtOnce, AtCommit);

        await database.AppliesAsync(AtOnce, AtCommit, BackToAtOnce);

        await Assert.That(await database.TableSqlAsync("app.player")).DoesNotContain("DEFERRABLE");

        await AssertAgreesAsync(Sqlite, database.DataSource, AtOnce, AtCommit, BackToAtOnce);

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT id || ' ' || team_id FROM \"app.player\" ORDER BY id"
                )
            )
            .IsEquivalentTo(["10 1"]);
    }

    [Test]
    public async Task PostgreSql_status_tells_the_other_time_in_both_directions()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        foreach (var statement in PostgreSqlTables)
        {
            await database.ExecuteAsync(statement);
        }

        await database.ExecuteAsync(
            "CREATE TABLE app.player (id integer PRIMARY KEY, "
                + "team_id integer NOT NULL CONSTRAINT of_team REFERENCES app.team (id))"
        );

        var notes = await BaselineAsync(PostgreSqlDirectory(Declared), database.DataSource);

        await Assert.That(notes).Contains("the schema declares DEFERRABLE INITIALLY DEFERRED");

        var message = await DivergenceAsync(PostgreSql, database.DataSource, Declared);

        const string remedy =
            "ALTER TABLE \"app\".\"player\" ALTER CONSTRAINT \"of_team\" DEFERRABLE INITIALLY DEFERRED;";

        await Assert.That(message).Contains("has INITIALLY IMMEDIATE").And.Contains(remedy);

        await database.ExecuteAsync(remedy);
        await AssertAgreesAsync(PostgreSql, database.DataSource, Declared);

        // The key of the database is checked at the commit, and the schema says nothing of it.
        await database.ExecuteAsync("DROP SCHEMA goodb CASCADE");
        await BaselineAsync(PostgreSqlDirectory(AtOnce), database.DataSource);
        await AssertRemarkAsync(PostgreSql, database.DataSource);

        // One that may be put off, and is not, is checked by each statement.
        await database.ExecuteAsync(
            "ALTER TABLE app.player ALTER CONSTRAINT of_team DEFERRABLE INITIALLY IMMEDIATE"
        );

        await AssertAgreesAsync(PostgreSql, database.DataSource, AtOnce);
        await database.ExecuteAsync("DROP SCHEMA goodb CASCADE");
        await BaselineAsync(PostgreSqlDirectory(Declared), database.DataSource);
        await DivergenceAsync(PostgreSql, database.DataSource, Declared);
    }

    [Test]
    [Arguments("REFERENCES \"app.team\" (id)", false)]
    [Arguments("REFERENCES \"app.team\" (id) DEFERRABLE", false)]
    [Arguments("REFERENCES \"app.team\" (id) DEFERRABLE INITIALLY IMMEDIATE", false)]
    [Arguments("REFERENCES \"app.team\" (id) NOT DEFERRABLE INITIALLY DEFERRED", false)]
    [Arguments("REFERENCES \"app.team\" (id) DEFERRABLE INITIALLY DEFERRED", true)]
    [Arguments("REFERENCES [app.team] deferrable /* later */ initially deferred", true)]
    [Arguments(
        "REFERENCES \"app.team\" (id) ON UPDATE CASCADE DEFERRABLE INITIALLY DEFERRED",
        true
    )]
    [Arguments(
        "CHECK (team_id > 0) CONSTRAINT of_team REFERENCES \"app.team\" DEFERRABLE INITIALLY DEFERRED",
        true
    )]
    // SQLite asks for no comma between two rules of a table.
    [Arguments(
        ", FOREIGN KEY (id) REFERENCES \"app.player\" (id)"
            + " FOREIGN KEY (team_id) REFERENCES \"app.team\" (id) DEFERRABLE INITIALLY DEFERRED",
        true
    )]
    public async Task Sqlite_status_tells_the_other_time_in_both_directions(
        string clause,
        bool isPutOff
    )
    {
        await using var database = SqliteAppliedDatabase.Create();

        foreach (var statement in SqliteTables)
        {
            await database.ExecuteAsync(statement);
        }

        await database.ExecuteAsync(
            $"CREATE TABLE \"app.player\" (id INTEGER NOT NULL PRIMARY KEY, team_id INTEGER NOT NULL {clause})"
        );

        // What SQLite itself does with the clause, which the reader of the statement has to agree with.
        await Assert.That(await IsPutOffBySqliteAsync(database)).IsEqualTo(isPutOff);

        await BaselineAsync(LanguageMigrations.SqliteDirectory([Declared]), database.DataSource);

        if (isPutOff)
        {
            await AssertAgreesAsync(Sqlite, database.DataSource, Declared);
            await database.ExecuteAsync("DROP TABLE goodb_migration_history");
            await BaselineAsync(LanguageMigrations.SqliteDirectory([AtOnce]), database.DataSource);
            await AssertRemarkAsync(Sqlite, database.DataSource);
        }
        else
        {
            var message = await DivergenceAsync(Sqlite, database.DataSource, Declared);

            await Assert
                .That(message)
                .Contains("has INITIALLY IMMEDIATE")
                .And.Contains(
                    "rebuild \"app.player\" with the clause of its foreign key over \"team_id\""
                )
                .And.Contains(
                    "only DEFERRABLE INITIALLY DEFERRED added (in place of its [NOT] DEFERRABLE [INITIALLY …], if it has one)"
                );

            await database.ExecuteAsync("DROP TABLE goodb_migration_history");
            await BaselineAsync(LanguageMigrations.SqliteDirectory([AtOnce]), database.DataSource);
            await AssertAgreesAsync(Sqlite, database.DataSource, AtOnce);
        }
    }

    // The rule of the database is not of the schema, and no change of the time may lose it.
    [Test]
    public async Task PostgreSql_keeps_an_adopted_delete_rule_when_the_time_changes()
    {
        const string rule =
            "SELECT conname || ' ' || confdeltype::text || ' ' || condeferred FROM pg_constraint WHERE contype = 'f'";

        await using var database = await AppliedDatabase.CreateAsync();

        foreach (var statement in PostgreSqlTables)
        {
            await database.ExecuteAsync(statement);
        }

        await database.ExecuteAsync(
            "CREATE TABLE app.player (id integer PRIMARY KEY, team_id integer NOT NULL "
                + "CONSTRAINT of_team REFERENCES app.team (id) ON DELETE CASCADE)"
        );

        await BaselineAsync(PostgreSqlDirectory(AtOnce), database.DataSource);
        await AppliesAsync(database, AtOnce, AtCommit);

        await Assert.That(await database.RowsAsync(rule)).IsEquivalentTo(["of_team c true"]);

        await AppliesAsync(database, AtOnce, AtCommit, BackToAtOnce);

        await Assert.That(await database.RowsAsync(rule)).IsEquivalentTo(["of_team c false"]);
    }

    [Test]
    public async Task PostgreSql_refuses_to_change_the_time_of_a_key_that_is_not_there()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await AppliesAsync(database, AtOnce);
        await database.ExecuteAsync("ALTER TABLE app.player DROP CONSTRAINT player_team_id_fkey");

        var applier = new MigrationApplier(database.DataSource, AppliedDatabase.ToolVersion);
        var report = await applier.ApplyAsync(PostgreSqlDirectory(AtOnce, AtCommit));

        await Assert
            .That(report.Refusal?.Message)
            .Contains("has no foreign key \"player_team_id_fkey\" over the columns");
    }

    [Test]
    public async Task The_remedy_of_the_time_alone_alters_the_key_and_keeps_what_only_the_database_says()
    {
        const string all = "MATCH FULL ON UPDATE CASCADE ON DELETE SET DEFAULT";

        const string remedy =
            "ALTER TABLE \"app\".\"player\" ALTER CONSTRAINT \"player_team_id_fkey\" DEFERRABLE INITIALLY DEFERRED;";

        await using var database = await AdoptedByPostgreSqlAsync(all, Declared);
        var message = await DivergenceAsync(PostgreSql, database.DataSource, Declared);

        await Assert.That(message).Contains(remedy).And.DoesNotContain("DROP CONSTRAINT");

        await database.ExecuteAsync(remedy);

        await Assert
            .That(await database.RowsAsync(DefinitionOfKey))
            .IsEquivalentTo([
                $"FOREIGN KEY (team_id) REFERENCES app.team(id) {all} DEFERRABLE INITIALLY DEFERRED",
            ]);

        var status = await StatusAsync(PostgreSql, database.DataSource, Declared);

        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
    }

    // To alter a key checks no row, and a key that is made again has them all checked.
    [Test]
    [Arguments("", "ALTER CONSTRAINT", true)]
    [Arguments(" @when_deleted(delete)", "DROP CONSTRAINT", false)]
    public async Task PostgreSql_status_tells_at_once_the_time_and_that_the_rows_were_not_checked(
        string rule,
        string remedy,
        bool isLeftUnchecked
    )
    {
        var declared = Declared.Replace(" @checked_at", $"{rule} @checked_at");
        await using var database = await AdoptedByPostgreSqlAsync("", declared);

        await database.ExecuteAsync(
            """
            ALTER TABLE app.player DROP CONSTRAINT player_team_id_fkey,
                ADD CONSTRAINT player_team_id_fkey FOREIGN KEY (team_id) REFERENCES app.team (id) NOT VALID;
            """
        );

        var status = await StatusAsync(PostgreSql, database.DataSource, declared);
        var message = status.Divergences.Single().Message;

        await Assert.That(message).Contains(remedy);
        await Assert.That(status.Warnings).Count().IsEqualTo(isLeftUnchecked ? 1 : 0);

        foreach (var said in status.Warnings.Prepend(message))
        {
            await database.ExecuteAsync(
                said[said.IndexOf("ALTER TABLE", StringComparison.Ordinal)..]
            );
        }

        await AssertAgreesAsync(PostgreSql, database.DataSource, declared);
    }

    [Test]
    public async Task The_remedy_of_a_key_that_is_made_again_keeps_the_time_and_says_what_it_would_lose()
    {
        const string deleteRule = """
            create module app
            create entity Team { id: Int @primary; name: String }
            create entity Player { id: Int @primary; team: Team @when_deleted(delete) }
            """;

        await using var putOff = await AdoptedByPostgreSqlAsync(
            "DEFERRABLE INITIALLY DEFERRED",
            deleteRule
        );

        await Assert
            .That(await DivergenceAsync(PostgreSql, putOff.DataSource, deleteRule))
            .EndsWith("ON DELETE CASCADE DEFERRABLE INITIALLY DEFERRED;");

        await using var more = await AdoptedByPostgreSqlAsync(
            "MATCH FULL ON UPDATE CASCADE DEFERRABLE INITIALLY IMMEDIATE",
            deleteRule
        );

        await Assert
            .That(await DivergenceAsync(PostgreSql, more.DataSource, deleteRule))
            .Contains("ON DELETE CASCADE;")
            .And.Contains("would lose MATCH FULL ON UPDATE CASCADE DEFERRABLE INITIALLY IMMEDIATE");
    }

    // The key of the schema is over another one of the target, so that it is made again (086).
    [Test]
    [Arguments("ON DELETE CASCADE DEFERRABLE INITIALLY DEFERRED", null)]
    [Arguments("ON DELETE SET NULL (room_id)", null)]
    [Arguments(
        "ON UPDATE CASCADE ON DELETE SET DEFAULT",
        "ON UPDATE CASCADE ON DELETE SET DEFAULT"
    )]
    public async Task The_remedy_of_another_referenced_key_keeps_what_the_schema_does_not_declare(
        string clause,
        string? lost
    )
    {
        const string declared = """
            create module app
            create entity Room { id: Int @primary; tenant_id: Int; other: Int; rules { unique(tenant_id, id); unique(tenant_id, other) } }
            create entity Booking { id: Int @primary; tenant_id: Int; room: Room? by (tenant_id shared, id) }
            """;

        await using var database = await AppliedDatabase.CreateAsync();

        await database.ExecuteAsync(
            $"""
            CREATE SCHEMA app;
            CREATE TABLE app.room (id integer PRIMARY KEY, tenant_id integer NOT NULL, other integer NOT NULL,
                UNIQUE (tenant_id, id), UNIQUE (tenant_id, other));
            CREATE TABLE app.booking (id integer PRIMARY KEY, tenant_id integer NOT NULL, room_id integer,
                CONSTRAINT of_room FOREIGN KEY (tenant_id, room_id) REFERENCES app.room (tenant_id, other) {clause});
            """
        );

        await BaselineAsync(PostgreSqlDirectory(declared), database.DataSource);
        var message = await DivergenceAsync(PostgreSql, database.DataSource, declared);
        var remedy = message[message.IndexOf("ALTER TABLE", StringComparison.Ordinal)..];
        var end = remedy.IndexOf(';') + 1;

        await database.ExecuteAsync(remedy[..end]);

        const string made = "FOREIGN KEY (tenant_id, room_id) REFERENCES app.room(tenant_id, id)";

        await Assert
            .That(await database.RowsAsync(DefinitionOfKey))
            .IsEquivalentTo([lost is null ? $"{made} {clause}" : made]);

        if (lost is null)
        {
            await Assert.That(remedy[end..]).IsEmpty();
        }
        else
        {
            await Assert.That(remedy[end..]).Contains($"would lose {lost}");
        }
    }

    // PostgreSQL takes no column in SET NULL that the key does not have, and a column that the key of the database left as
    // it was may take no null.
    [Test]
    [Arguments(
        false,
        "(tenant_id, room_id)",
        "ON DELETE SET NULL (room_id)",
        " ON DELETE SET NULL",
        ""
    )]
    [Arguments(
        false,
        "(tenant_id, room_id)",
        "ON DELETE SET NULL (tenant_id)",
        "",
        " The new key no longer sets \"tenant_id\" to null, as that of the database does."
    )]
    [Arguments(
        false,
        "(tenant_id, room_id)",
        "ON DELETE SET NULL",
        " ON DELETE SET NULL",
        " The new key no longer sets \"tenant_id\" to null, as that of the database does."
    )]
    [Arguments(
        false,
        "(tenant_id, room_id)",
        "ON UPDATE CASCADE ON DELETE SET NULL",
        " ON DELETE SET NULL",
        " That would lose ON UPDATE CASCADE, which the foreign key of the database has: add to it what you want to keep."
            + " The new key no longer sets \"tenant_id\" to null, as that of the database does."
    )]
    [Arguments(true, "(room_id)", "ON DELETE SET NULL", " ON DELETE SET NULL (room_id)", "")]
    public async Task The_remedy_of_PostgreSql_sets_to_null_only_columns_that_both_keys_have(
        bool isDeclaredOverBoth,
        string columns,
        string clause,
        string kept,
        string said
    )
    {
        var declared = Booking(isDeclaredOverBoth);
        var referenced = columns.Replace("room_id", "id");
        await using var database = await AppliedDatabase.CreateAsync();

        await database.ExecuteAsync(
            $"""
            CREATE SCHEMA app;
            CREATE TABLE app.room (id integer PRIMARY KEY, tenant_id integer NOT NULL, UNIQUE (tenant_id, id));
            CREATE TABLE app.booking (id integer PRIMARY KEY, tenant_id integer NOT NULL, room_id integer,
                FOREIGN KEY {columns} REFERENCES app.room {referenced} {clause});
            """
        );

        await BaselineAsync(PostgreSqlDirectory(declared), database.DataSource);
        var message = await DivergenceAsync(PostgreSql, database.DataSource, declared);
        var remedy = message[message.IndexOf("ALTER TABLE", StringComparison.Ordinal)..];
        var end = remedy.IndexOf(';') + 1;

        await database.ExecuteAsync(remedy[..end]);

        var made = isDeclaredOverBoth
            ? "FOREIGN KEY (tenant_id, room_id) REFERENCES app.room(tenant_id, id)"
            : "FOREIGN KEY (room_id) REFERENCES app.room(id)";

        await Assert
            .That(await database.RowsAsync(DefinitionOfKey))
            .IsEquivalentTo([$"{made}{kept}"]);

        await Assert.That(remedy[end..]).IsEqualTo(said);
    }

    // SQLite sets every column of the key to null, so the rule goes only with a key that has no other column.
    [Test]
    [Arguments(false, "(tenant_id, room_id)", " ON DELETE SET NULL", "tenant_id")]
    [Arguments(true, "(room_id)", "", "room_id")]
    public async Task The_remedy_of_Sqlite_sets_to_null_no_column_that_the_database_did_not(
        bool isDeclaredOverBoth,
        string columns,
        string kept,
        string noLongerSet
    )
    {
        var declared = Booking(isDeclaredOverBoth);
        var referenced = columns.Replace("room_id", "id");
        await using var database = SqliteAppliedDatabase.Create();

        await database.ExecuteAsync(
            $"""
            CREATE TABLE "app.room" (id INTEGER NOT NULL PRIMARY KEY, tenant_id INTEGER NOT NULL, UNIQUE (tenant_id, id));
            CREATE TABLE "app.booking" (id INTEGER NOT NULL PRIMARY KEY, tenant_id INTEGER NOT NULL, room_id INTEGER,
                FOREIGN KEY {columns} REFERENCES "app.room" {referenced} ON DELETE SET NULL);
            """
        );

        await BaselineAsync(LanguageMigrations.SqliteDirectory([declared]), database.DataSource);
        var message = await DivergenceAsync(Sqlite, database.DataSource, declared);

        await Assert
            .That(message)
            .Contains($"\"id\"){kept}, run PRAGMA")
            .And.EndsWith(
                $"after COMMIT. The new key no longer sets \"{noLongerSet}\" to null, as that of the database does."
            );
    }

    [Test]
    public async Task The_remedy_of_Sqlite_adds_the_time_and_says_what_a_new_clause_would_lose()
    {
        const string deleteRule = """
            create module app
            create entity Team { id: Int @primary; name: String }
            create entity Player { id: Int @primary; team: Team @when_deleted(delete) }
            """;

        const string adopted = "ON UPDATE CASCADE";

        await using var time = await AdoptedBySqliteAsync($"{adopted} ON DELETE SET DEFAULT");
        await BaselineAsync(LanguageMigrations.SqliteDirectory([Declared]), time.DataSource);

        await Assert
            .That(await DivergenceAsync(Sqlite, time.DataSource, Declared))
            .Contains("kept as it is written there")
            .And.Contains("only DEFERRABLE INITIALLY DEFERRED added");

        await using var rule = await AdoptedBySqliteAsync(adopted);
        await BaselineAsync(LanguageMigrations.SqliteDirectory([deleteRule]), rule.DataSource);

        await Assert
            .That(await DivergenceAsync(Sqlite, rule.DataSource, deleteRule))
            .Contains("(\"id\") ON DELETE CASCADE, run PRAGMA")
            .And.Contains($"would lose {adopted}");
    }

    [Test]
    [Arguments("")]
    [Arguments(" DEFERRABLE")]
    [Arguments(" NOT DEFERRABLE INITIALLY IMMEDIATE")]
    public async Task What_the_remedy_of_Sqlite_says_of_the_time_alone_keeps_the_rest_of_the_clause(
        string time
    )
    {
        const string rest = "ON UPDATE CASCADE ON DELETE SET DEFAULT";
        const string putOff = "DEFERRABLE INITIALLY DEFERRED";

        // The clause as it is written, with the time in place of its [NOT] DEFERRABLE [INITIALLY …].
        var kept = Regex.Replace(rest + time, "(NOT )?DEFERRABLE( INITIALLY [A-Z]+)?", "").Trim();

        await using var database = await AdoptedBySqliteAsync(rest + time);
        await BaselineAsync(LanguageMigrations.SqliteDirectory([Declared]), database.DataSource);
        await database.ExecuteAsync("INSERT INTO \"app.team\" VALUES (2, 'Blues')");
        await database.ExecuteAsync("INSERT INTO \"app.player\" VALUES (20, 2)");

        await Assert
            .That(await DivergenceAsync(Sqlite, database.DataSource, Declared))
            .Contains(
                $"only {putOff} added (in place of its [NOT] DEFERRABLE [INITIALLY …], if it has one)"
            );

        var failure = await database.RunScriptAsync(
            $"""
            PRAGMA foreign_keys = OFF;
            BEGIN;
            CREATE TABLE "app.player_new" (id INTEGER NOT NULL PRIMARY KEY,
                team_id INTEGER NOT NULL REFERENCES "app.team" (id) {kept} {putOff});
            INSERT INTO "app.player_new" SELECT id, team_id FROM "app.player";
            DROP TABLE "app.player";
            ALTER TABLE "app.player_new" RENAME TO "app.player";
            PRAGMA foreign_key_check;
            COMMIT;
            PRAGMA foreign_keys = ON;
            """
        );

        await Assert.That(failure).IsEmpty();

        var status = await StatusAsync(Sqlite, database.DataSource, Declared);

        await Assert.That(status.Divergences).IsEmpty();
        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT on_update, on_delete FROM pragma_foreign_key_list('app.player')"
                )
            )
            .IsEquivalentTo(["CASCADE|SET DEFAULT"]);

        await Assert.That(await IsPutOffBySqliteAsync(database)).IsTrue();
        await Assert.That(await database.DataAsync("app.player")).IsEquivalentTo(["10|1", "20|2"]);
    }

    [Test]
    public async Task Sqlite_rebuilds_an_adopted_key_only_where_nothing_of_it_is_lost()
    {
        const string cascade = "ON DELETE CASCADE";
        const string putOff = "DEFERRABLE INITIALLY DEFERRED";

        const string another = """
            module app
            alter entity Player { add number: Int = 1; add unique(number) }
            """;

        const string ofTheDelete = """
            module app
            alter entity Player { alter team: Team @when_deleted(delete) }
            """;

        const string ofBoth = """
            module app
            alter entity Player { alter team: Team @when_deleted(delete) @checked_at(commit) }
            """;

        // Each says less than the key of the database has.
        await Assert.That(await AdoptedAsync(putOff, another)).IsEqualTo("ORM249");
        await Assert.That(await AdoptedAsync(cascade, AtCommit)).IsEqualTo("ORM249");
        await Assert.That(await AdoptedAsync(putOff, ofTheDelete)).IsEqualTo("ORM249");
        await Assert.That(await AdoptedAsync($"{cascade} {putOff}", AtCommit)).IsEqualTo("ORM249");

        // Nor does one that takes the time away say the rule.
        await Assert
            .That(await AdoptedAsync($"{cascade} {putOff}", BackToAtOnce, Declared))
            .IsEqualTo("ORM249");

        // Each says all that it has.
        await Assert.That(await AdoptedAsync(putOff, AtCommit)).IsNull();
        await Assert.That(await AdoptedAsync(putOff, ofBoth)).IsNull();
        await Assert.That(await AdoptedAsync(cascade, ofBoth)).IsNull();
        await Assert.That(await AdoptedAsync($"{cascade} {putOff}", ofBoth)).IsNull();

        await Assert
            .That(await AdoptedAsync($"{cascade} {putOff}", ofTheDelete, Declared))
            .IsNull();
    }

    [Test]
    public async Task Rows_that_need_each_other_are_written_and_their_table_altered_in_one_migration()
    {
        await using var postgres = await AppliedDatabase.CreateAsync();
        await AppliesAsync(postgres, Mutual, RowsAndThenTables);

        await Assert
            .That(
                await postgres.RowsAsync("SELECT id || ' ' || captain_id FROM app.team ORDER BY id")
            )
            .IsEquivalentTo(["1 10", "2 20"]);

        await using var sqlite = SqliteAppliedDatabase.Create();
        await sqlite.AppliesAsync(Mutual, RowsAndThenTables);

        await Assert
            .That(
                await sqlite.RowsAsync(
                    "SELECT id || ' ' || team_id FROM \"app.player\" ORDER BY id"
                )
            )
            .IsEquivalentTo(["10 1", "20 2"]);
    }

    // What a block does is not known, so one that alters a table has the rows checked itself.
    [Test]
    public async Task PostgreSql_block_that_alters_a_table_after_rows_has_them_checked_first()
    {
        const string rows = """
            module app
            insert Team t { t.id = 1; t.captain.id = 10 }
            insert Player p { p.id = 10; p.team.id = 1 }

            """;

        const string alter = "ALTER TABLE app.team ADD COLUMN note text;";

        await using var database = await AppliedDatabase.CreateAsync();
        await AppliesAsync(database, Mutual);
        var applier = new MigrationApplier(database.DataSource, AppliedDatabase.ToolVersion);

        var refused = await applier.ApplyAsync(
            PostgreSqlDirectory(Mutual, $"{rows}postgres::sql {{ {alter} }}")
        );

        await Assert.That(refused.Refusal?.Message).Contains("pending trigger events");

        await AppliesAsync(
            database,
            Mutual,
            $"{rows}postgres::sql {{ SET CONSTRAINTS ALL IMMEDIATE; {alter} }}"
        );

        await Assert
            .That(await database.RowsAsync("SELECT id || ' ' || captain_id FROM app.team"))
            .IsEquivalentTo(["1 10"]);
    }

    // The migrations do not know of the time of an adopted key: a block says it, or the schema does.
    [Test]
    public async Task PostgreSql_alters_no_table_after_rows_of_an_adopted_key_that_waits_unless_a_block_checks_them()
    {
        const string rows = """
            module app
            insert Team t { t.id = 1; t.name = "Reds" }
            insert Player p { p.id = 10; p.team.id = 1 }

            """;

        const string alter = "alter entity Player { add number: Int? }";

        await using var database = await AdoptedByPostgreSqlAsync(
            "DEFERRABLE INITIALLY DEFERRED",
            AtOnce
        );

        var applier = new MigrationApplier(database.DataSource, AppliedDatabase.ToolVersion);
        var refused = await applier.ApplyAsync(PostgreSqlDirectory(AtOnce, rows + alter));

        await Assert
            .That(refused.Refusal?.Message)
            .Contains("55006")
            .And.Contains("pending trigger events");

        await AppliesAsync(
            database,
            AtOnce,
            $"{rows}postgres::sql {{ SET CONSTRAINTS ALL IMMEDIATE; }}\n{alter}"
        );

        await using var declared = await AdoptedByPostgreSqlAsync(
            "DEFERRABLE INITIALLY DEFERRED",
            AtOnce
        );

        await AppliesAsync(declared, AtOnce, AtCommit, rows + alter);

        await Assert
            .That(await declared.RowsAsync("SELECT id || ' ' || team_id FROM app.player"))
            .IsEquivalentTo(["10 1"]);
    }

    // The block leaves the checks at each statement until the end of the transaction, whatever came before it.
    [Test]
    public async Task PostgreSql_writes_rows_that_need_each_other_after_a_block_that_had_them_checked()
    {
        const string rows = """
            module app
            insert Team t { t.id = 1; t.captain.id = 10 }
            insert Player p { p.id = 10; p.team.id = 1 }
            postgres::sql { SET CONSTRAINTS ALL IMMEDIATE; ALTER TABLE app.team ADD COLUMN note text; }
            insert Team t { t.id = 2; t.captain.id = 20 }
            insert Player p { p.id = 20; p.team.id = 2 }
            alter entity Team { add name: String? }
            """;

        await using var database = await AppliedDatabase.CreateAsync();
        await AppliesAsync(database, Mutual, rows);

        await Assert
            .That(
                await database.RowsAsync("SELECT id || ' ' || captain_id FROM app.team ORDER BY id")
            )
            .IsEquivalentTo(["1 10", "2 20"]);
    }

    [Test]
    public async Task The_script_of_PostgreSql_does_the_same()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        var script = MigrationScript.Write(
            PostgreSqlDirectory(Mutual, RowsAndThenTables).Sequence,
            AppliedDatabase.ToolVersion
        );

        await Assert.That(script.Refusal).IsNull();

        await database.ExecuteAsync(script.Script!);

        await Assert
            .That(
                await database.RowsAsync("SELECT id || ' ' || captain_id FROM app.team ORDER BY id")
            )
            .IsEquivalentTo(["1 10", "2 20"]);
    }

    // The fill writes the rows that the same migration wrote, and requires the column at once.
    [Test]
    public async Task PostgreSql_fills_a_reference_and_requires_it()
    {
        const string initial = """
            create module app
            create entity Team { id: Int @primary }
            create entity Player { id: Int @primary; team: Team? @checked_at(commit); number: Int? }
            """;

        const string fill = """
            module app
            insert Team t { t.id = 1 }
            insert Player p { p.id = 10; p.team.id = 1 }
            alter entity Player { alter number: Int = 7 }
            alter entity Player { alter team: Team @checked_at(commit) }
            """;

        await using var database = await AppliedDatabase.CreateAsync();
        await AppliesAsync(database, initial, fill);

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT id || ' ' || team_id || ' ' || number FROM app.player"
                )
            )
            .IsEquivalentTo(["10 1 7"]);
    }

    [Test]
    public async Task PostgreSql_writes_rows_of_a_forced_table_whose_keys_wait()
    {
        const string initial = """
            create module app
            create session tenant: Int
            create entity Team { id: Int @primary }
            create entity Player {
                id: Int @primary
                tenant: Int
                team: Team @checked_at(commit)
                rules { postgres::policy(tenant == session::tenant, force: true) }
            }
            """;

        const string rows = """
            module app
            insert Team t { t.id = 1 }
            insert Player p { p.id = 10; p.tenant = 1; p.team.id = 1 }
            insert Player p { p.id = 11; p.tenant = 2; p.team.id = 1 }
            """;

        await using var database = await AppliedDatabase.CreateAsync();
        await AppliesAsync(await OwnerWithoutBypassAsync(database), initial, rows);

        await Assert
            .That(
                await database.RowsAsync("SELECT id || ' ' || team_id FROM app.player ORDER BY id")
            )
            .IsEquivalentTo(["10 1", "11 1"]);
    }

    [Test]
    public async Task Rows_that_refer_to_nothing_refuse_the_migration_at_its_end()
    {
        const string wrong = """
            module app
            insert Team t { t.id = 1; t.captain.id = 99 }
            """;

        await using var postgres = await AppliedDatabase.CreateAsync();
        await AppliesAsync(postgres, Mutual);

        var applier = new MigrationApplier(postgres.DataSource, AppliedDatabase.ToolVersion);
        var refused = await applier.ApplyAsync(PostgreSqlDirectory(Mutual, wrong));

        await Assert.That(refused.Refusal?.Message).Contains("team_captain_id_fkey");
        await Assert.That(await postgres.RowsAsync("SELECT id::text FROM app.team")).IsEmpty();
        await Assert.That(await postgres.RecordedAsync()).Count().IsEqualTo(1);

        await using var sqlite = SqliteAppliedDatabase.Create();
        await sqlite.AppliesAsync(Mutual);
        var report = await sqlite.ApplyAsync(Mutual, wrong);

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM244");
        await Assert.That(await sqlite.DataAsync("app.team")).IsEmpty();
    }

    // The code by which a migration refuses a database that was taken over with that clause, or null once it applied it
    // and 'status' finds nothing to say.
    private static async Task<string?> AdoptedAsync(
        string clause,
        string migration,
        string adopted = AtOnce
    )
    {
        await using var database = await AdoptedBySqliteAsync(clause);
        await BaselineAsync(LanguageMigrations.SqliteDirectory([adopted]), database.DataSource);
        var report = await database.ApplyAsync(adopted, migration);

        if (report.Refusal is { } refusal)
        {
            return refusal.Code;
        }

        await AssertAgreesAsync(Sqlite, database.DataSource, adopted, migration);

        return null;
    }

    // A superuser is held by no policy, so a forced one says something only of another role.
    private static async Task<IDataSource> OwnerWithoutBypassAsync(AppliedDatabase database)
    {
        var role = $"checked_{Guid.NewGuid():N}";
        var connection = new NpgsqlConnectionStringBuilder(database.ConnectionString);

        await database.ExecuteAsync(
            $"CREATE ROLE {role} LOGIN PASSWORD 'checked' NOSUPERUSER NOBYPASSRLS; "
                + $"GRANT CREATE ON DATABASE \"{connection.Database}\" TO {role}; "
                + $"GRANT ALL ON SCHEMA public TO {role}"
        );

        connection.Username = role;
        connection.Password = "checked";

        return GoodbPostgres.CreateDataSource(connection.ConnectionString);
    }

    private static string Booking(bool isOverBoth)
    {
        var parts = isOverBoth ? " by (tenant_id shared, id)" : string.Empty;

        return $$"""
            create module app
            create entity Room { id: Int @primary; tenant_id: Int; rules { unique(tenant_id, id) } }
            create entity Booking { id: Int @primary; tenant_id: Int; room: Room?{{parts}} }
            """;
    }

    // A database that was taken over by the migrations with that clause on its key.
    private static async Task<AppliedDatabase> AdoptedByPostgreSqlAsync(
        string clause,
        string declared
    )
    {
        var database = await AppliedDatabase.CreateAsync();

        foreach (var statement in PostgreSqlTables)
        {
            await database.ExecuteAsync(statement);
        }

        await database.ExecuteAsync(
            "CREATE TABLE app.player (id integer PRIMARY KEY, team_id integer NOT NULL "
                + $"REFERENCES app.team (id) {clause})"
        );

        await BaselineAsync(PostgreSqlDirectory(declared), database.DataSource);

        return database;
    }

    private static async Task<SqliteAppliedDatabase> AdoptedBySqliteAsync(string clause)
    {
        var database = SqliteAppliedDatabase.Create();

        foreach (var statement in SqliteTables)
        {
            await database.ExecuteAsync(statement);
        }

        await database.ExecuteAsync(
            "CREATE TABLE \"app.player\" (id INTEGER NOT NULL PRIMARY KEY, "
                + $"team_id INTEGER NOT NULL REFERENCES \"app.team\" (id) {clause})"
        );

        return database;
    }

    private static async Task<bool> IsPutOffBySqliteAsync(SqliteAppliedDatabase database)
    {
        var failure = await database.RunScriptAsync(
            """
            PRAGMA foreign_keys = ON;
            BEGIN;
            INSERT INTO "app.player" VALUES (10, 1);
            INSERT INTO "app.team" VALUES (1, 'Reds');
            COMMIT;
            """
        );

        return failure.Length == 0;
    }

    private static async Task<string> BaselineAsync(
        PreparedDirectory directory,
        IDataSource dataSource
    )
    {
        var report = await new MigrationRecorder(
            directory,
            dataSource,
            AppliedDatabase.ToolVersion
        ).BaselineAsync();

        await Assert.That(report.Refusal).IsNull();

        return string.Join('\n', report.Notes);
    }

    private static async Task AssertAgreesAsync(
        IMigrationDatabase database,
        IDataSource dataSource,
        params string[] texts
    )
    {
        var status = await StatusAsync(database, dataSource, texts);

        await Assert.That(status.Divergences).IsEmpty();
        await Assert.That(status.Warnings).IsEmpty();
        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
    }

    private static async Task<string> DivergenceAsync(
        IMigrationDatabase database,
        IDataSource dataSource,
        params string[] texts
    )
    {
        var status = await StatusAsync(database, dataSource, texts);

        await Assert.That(status.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(status.Divergences.Select(x => x.Code)).IsEquivalentTo(["ORM598"]);

        return status.Divergences[0].Message;
    }

    private static async Task AssertRemarkAsync(IMigrationDatabase database, IDataSource dataSource)
    {
        var status = await StatusAsync(database, dataSource, AtOnce);

        await Assert.That(status.Divergences).IsEmpty();

        await Assert
            .That(string.Join('\n', status.Warnings))
            .Contains("has DEFERRABLE INITIALLY DEFERRED, which the schema does not declare");
    }

    private static async Task<MigrationStatus> StatusAsync(
        IMigrationDatabase database,
        IDataSource dataSource,
        params string[] texts
    )
    {
        var reading = ReadableDirectory.From(LanguageMigrations.Files(texts));
        var reader = new MigrationStatusReader(reading.Directory!, database);

        return await reader.ReadAsync(dataSource, project: null);
    }

    private static Task AppliesAsync(AppliedDatabase database, params string[] texts) =>
        AppliesAsync(database.DataSource, texts);

    private static async Task AppliesAsync(IDataSource dataSource, params string[] texts)
    {
        var applier = new MigrationApplier(dataSource, AppliedDatabase.ToolVersion);
        var report = await applier.ApplyAsync(PostgreSqlDirectory(texts));

        await Assert.That(report.Refusal?.Message).IsNull();
    }

    private static PreparedDirectory PostgreSqlDirectory(params string[] texts)
    {
        var reading = ReadableDirectory.From(LanguageMigrations.Files(texts));

        return reading.Directory is { } directory
            ? PreparedDirectory.Of(directory, PostgreSqlMigrationDatabase.Instance)
            : throw new InvalidOperationException(
                string.Join("\n", reading.Diagnostics.Select(x => x.Message))
            );
    }
}
