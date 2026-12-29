using Goodb.Migrations.Applying;
using Goodb.Provider.PostgreSql;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// 049 beside column types (044), bytes (054), checks in SQL (061) and policies (041) in the tables of external
/// entities, and what is refused when the database cannot answer about them.
/// </summary>
public sealed class ExternalEntityFeatureConformanceTests
{
    private const string Typed =
        "create module platform; "
        + "external entity platform.Label { id: Uuid @primary @postgres::column_type(\"varchar(36)\"); "
        + "code: String @postgres::column_type(\"char(4)\"); content: Bytes; } "
        + "create entity platform.Tag { id: Int @primary; label: platform.Label; }";

    [Test]
    public async Task An_external_table_of_the_declared_column_types_is_taken_and_referred_to()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        await database.ExecuteAsync(
            "CREATE SCHEMA platform; CREATE DOMAIN platform.identifier AS varchar(36); "
                + "CREATE TABLE platform.label (id platform.identifier PRIMARY KEY, code char(4) NOT NULL, "
                + "content bytea NOT NULL)"
        );

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            Directory(("base", Typed))
        );

        await Assert.That(report.Refusal).IsNull();

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT format_type(atttypid, atttypmod) FROM pg_attribute "
                        + "WHERE attrelid = 'platform.tag'::regclass AND attname = 'label_id'"
                )
            )
            .IsEquivalentTo(["character varying(36)"]);
    }

    // A member that names a column type takes that type, and not another that would hold its values.
    [Test]
    public async Task A_column_of_another_type_than_the_named_one_is_refused()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        await database.ExecuteAsync(
            "CREATE SCHEMA platform; CREATE TABLE platform.label (id uuid PRIMARY KEY, code text NOT NULL, "
                + "content text NOT NULL)"
        );

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            Directory(("base", Typed))
        );

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM436");

        await Assert
            .That(report.Refusal!.Message)
            .Contains(
                "\"id\" of \"platform\".\"label\" is uuid, and the declared type is character varying"
            );

        await Assert
            .That(report.Refusal.Message)
            .Contains(
                "\"code\" of \"platform\".\"label\" is text, and the declared type is character"
            );

        await Assert
            .That(report.Refusal.Message)
            .Contains(
                "\"content\" of \"platform\".\"label\" is text, and the declared type is bytea"
            );

        await Assert.That(report.Applied).IsEmpty();
    }

    // 'to_regtype' knows no such type: it is told as a difference, and the question itself does not fail.
    [Test]
    public async Task A_declared_type_that_the_database_does_not_know_is_told()
    {
        const string migration =
            "create module platform; "
            + "external entity platform.Label { id: Int @primary; "
            + "name: String @postgres::column_type(\"public.citext\"); }";

        await using var database = await AppliedDatabase.CreateAsync();

        await database.ExecuteAsync(
            "CREATE SCHEMA platform; CREATE TABLE platform.label (id integer PRIMARY KEY, name text NOT NULL)"
        );

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            Directory(("base", migration))
        );

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM436");

        await Assert
            .That(report.Refusal!.Message)
            .Contains("is text, and the declared type is citext");
    }

    // What the database holds beyond the columns is its own: a check in SQL and a policy are not compared.
    [Test]
    public async Task A_check_in_sql_of_an_external_entity_is_not_looked_for()
    {
        const string migration =
            "create module platform; "
            + "external "
            + "entity platform.Label { id: Int @primary; name: String; rules { check(\"length(name) > 0\", language: \"sql\", name: \"label_name\"); } }";

        await using var database = await AppliedDatabase.CreateAsync();

        await database.ExecuteAsync(
            "CREATE SCHEMA platform; CREATE TABLE platform.label (id integer PRIMARY KEY, name text NOT NULL); "
                + "ALTER TABLE platform.label ENABLE ROW LEVEL SECURITY"
        );

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            Directory(("base", migration))
        );

        await Assert.That(report.Refusal).IsNull();

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT count(*) FROM pg_constraint WHERE conname = 'label_name'"
                )
            )
            .IsEquivalentTo(["0"]);
    }

    // A policy is made by a migration, which makes nothing of an external table.
    [Test]
    [Arguments(
        "external "
            + "entity Op { id: Int @primary; tenant_id: Uuid; rules { postgres::policy(tenant_id == session::tenant_id); } }"
    )]
    [Arguments(
        "external entity Op { id: Int @primary; tenant_id: Uuid; } "
            + "alter entity Op { add postgres::policy(tenant_id == session::tenant_id); }"
    )]
    public async Task A_migration_gives_no_policy_to_an_external_entity(string written)
    {
        var migration = "create module app; create session tenant_id: Uuid; " + written;

        await Assert
            .That(() => Directory(("base", migration)))
            .Throws<InvalidOperationException>()
            .WithMessageContaining("ORM433");
    }

    // The foreign key that 'keep' took away is not made again in a table that another project has taken over.
    [Test]
    public async Task A_kept_entity_that_comes_back_as_external_has_nothing_made_for_it()
    {
        const string created =
            "create module platform; create entity platform.Place { id: Int @primary; } "
            + "create entity platform.Operator { id: Int @primary; place: platform.Place; }";

        const string kept = "keep entity platform.Operator;";

        const string external =
            "external entity platform.Operator { id: Int @primary; place: platform.Place; }";

        const string foreignKeys =
            "SELECT count(*) FROM pg_constraint "
            + "WHERE conrelid = 'platform.operator'::regclass AND contype = 'f'";

        await using var database = await AppliedDatabase.CreateAsync();
        var applier = new MigrationApplier(database.DataSource, "1");
        await applier.ApplyAsync(Directory(("base", created), ("kept", kept)));
        var before = await database.RowsAsync(foreignKeys);

        var report = await applier.ApplyAsync(
            Directory(("base", created), ("kept", kept), ("external", external))
        );

        await Assert.That(report.Refusal).IsNull();
        await Assert.That(await database.RowsAsync(foreignKeys)).IsEquivalentTo(before);
    }

    // A statement that says what a table is to the project takes nothing from the keys that wait for that table.
    [Test]
    [Arguments("external")]
    [Arguments("adopt")]
    [Arguments("create")]
    [Arguments("declare")]
    [Arguments("declared reference")]
    [Arguments("renamed reference")]
    public async Task A_foreign_key_that_waits_for_an_entity_declared_below_is_made(string word)
    {
        const string module = "create module platform; ";
        const string declared = "entity platform.Operator { id: Int @primary; }";

        const string job =
            "create entity platform.Job { id: Int @primary; op: platform.Operator; } ";

        (string, string)[] migrations = word switch
        {
            "external" => [("base", module + job + "external " + declared)],
            "adopt" =>
            [
                ("base", module + "external " + declared),
                ("adopted", job + "adopt " + declared),
            ],
            "declare" =>
            [
                (
                    "base",
                    module
                        + job
                        + "create entity platform.Note { id: Int @primary; } "
                        + "declare { alter entity platform.Note { add text: String; } } run { "
                        + "postgres::sql { ALTER TABLE platform.note ADD text text NOT NULL; } "
                        + "sqlite::sql { ALTER TABLE \"platform.note\" ADD \"text\" TEXT NOT NULL DEFAULT ''; } } "
                        + "create "
                        + declared
                ),
            ],
            // The SQL of the person says nothing of the key, whose target is not there yet.
            "declared reference" =>
            [
                (
                    "base",
                    module
                        + "create entity platform.Job { id: Int @primary; } "
                        + "declare { alter entity platform.Job { add op: platform.Operator?; } } run { "
                        + "postgres::sql { ALTER TABLE platform.job ADD op_id integer; } "
                        + "sqlite::sql { ALTER TABLE \"platform.job\" ADD \"op_id\" INTEGER; } } "
                        + "create "
                        + declared
                ),
            ],
            "renamed reference" =>
            [
                (
                    "base",
                    module
                        + job
                        + "declare { alter entity platform.Job { rename op to operator; } } run { "
                        + "postgres::sql { ALTER TABLE platform.job RENAME op_id TO operator_id; } "
                        + "sqlite::sql { ALTER TABLE \"platform.job\" RENAME \"op_id\" TO \"operator_id\"; } } "
                        + "create "
                        + declared
                ),
            ],
            // The key waits across the statement of an entity that has no part in it.
            _ =>
            [
                (
                    "base",
                    module
                        + job
                        + "external entity platform.Other { id: Int @primary; } create "
                        + declared
                ),
            ],
        };

        var table = word is "external" or "adopt" ? "operator" : "other";

        await using var postgres = await AppliedDatabase.CreateAsync();

        await postgres.ExecuteAsync(
            $"CREATE SCHEMA platform; CREATE TABLE platform.{table} (id integer PRIMARY KEY)"
        );

        var report = await new MigrationApplier(postgres.DataSource, "1").ApplyAsync(
            Directory(migrations)
        );

        await using var sqlite = SqliteAppliedDatabase.Create();

        await sqlite.ExecuteAsync(
            $"CREATE TABLE \"platform.{table}\" (\"id\" INTEGER NOT NULL PRIMARY KEY)"
        );

        var sqliteReport = await sqlite.ApplyAsync(SqliteDirectory(migrations));

        await Assert.That(report.Refusal).IsNull();
        await Assert.That(sqliteReport.Refusal).IsNull();

        await Assert
            .That(
                await postgres.RowsAsync(
                    "SELECT count(*) FROM pg_constraint "
                        + "WHERE conrelid = 'platform.job'::regclass AND contype = 'f'"
                )
            )
            .IsEquivalentTo(["1"]);

        await Assert
            .That(
                await sqlite.RowsAsync(
                    "SELECT count(*) FROM pragma_foreign_key_list('platform.job')"
                )
            )
            .IsEquivalentTo(["1"]);
    }

    // What becomes external is forgotten by the translation, and what is adopted is there for it: a change that follows
    // neither drops the one nor makes anything of the other.
    [Test]
    [Arguments("handed over", 0)]
    [Arguments("handed over with a reference", 1)]
    [Arguments("kept and handed over", 0)]
    [Arguments("adopted", 0)]
    public async Task What_follows_a_change_of_owner_leaves_the_table_as_it_is(
        string scenario,
        int keys
    )
    {
        const string module =
            "create module platform; create entity platform.Place { id: Int @primary; } ";

        const string alone = "entity platform.Operator { id: Int @primary; }";

        const string placed =
            "entity platform.Operator { id: Int @primary; place: platform.Place; }";

        const string other = " create entity platform.Other { id: Int @primary; }";

        const string third =
            "create entity platform.Third { id: Int @primary; place: platform.Place; }";

        (string, string)[] migrations = scenario switch
        {
            "handed over" =>
            [
                ("base", module + "create " + alone),
                ("handed", "external " + alone + other),
                ("later", third),
            ],
            "handed over with a reference" =>
            [
                ("base", module + "create " + placed),
                ("handed", "external " + placed + other),
                ("later", third),
            ],
            "kept and handed over" =>
            [
                ("base", module + "create " + alone),
                ("kept", "keep entity platform.Operator;"),
                ("handed", "external " + alone + other),
                ("later", third),
            ],
            _ =>
            [
                ("base", module + "external " + placed),
                ("adopted", "adopt " + placed + other),
                ("later", third),
            ],
        };

        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();

        if (scenario == "adopted")
        {
            await postgres.ExecuteAsync(
                "CREATE SCHEMA platform; "
                    + "CREATE TABLE platform.operator (id integer PRIMARY KEY, place_id integer NOT NULL)"
            );

            await sqlite.ExecuteAsync(
                "CREATE TABLE \"platform.operator\" "
                    + "(\"id\" INTEGER NOT NULL PRIMARY KEY, \"place_id\" INTEGER NOT NULL)"
            );
        }

        var report = await new MigrationApplier(postgres.DataSource, "1").ApplyAsync(
            Directory(migrations)
        );

        var sqliteReport = await sqlite.ApplyAsync(SqliteDirectory(migrations));

        await Assert.That(report.Refusal).IsNull();
        await Assert.That(sqliteReport.Refusal).IsNull();

        await Assert
            .That(await postgres.RowsAsync("SELECT to_regclass('platform.operator') IS NOT NULL"))
            .IsEquivalentTo(["True"]);

        await Assert
            .That(
                await sqlite.RowsAsync(
                    "SELECT count(*) FROM sqlite_schema WHERE name = 'platform.operator'"
                )
            )
            .IsEquivalentTo(["1"]);

        await Assert
            .That(
                await postgres.RowsAsync(
                    "SELECT count(*) FROM pg_constraint "
                        + "WHERE conrelid = 'platform.operator'::regclass AND contype = 'f'"
                )
            )
            .IsEquivalentTo([keys == 0 ? "0" : "1"]);

        await Assert
            .That(
                await sqlite.RowsAsync(
                    "SELECT count(*) FROM pragma_foreign_key_list('platform.operator')"
                )
            )
            .IsEquivalentTo([keys == 0 ? "0" : "1"]);
    }

    // A statement that needs a name that a table handed over after it holds does not take that table with it. The name of
    // a constraint is one of the schema on PostgreSQL only.
    [Test]
    public async Task A_name_held_by_a_table_handed_over_below_keeps_that_table()
    {
        const string operators =
            "entity platform.Operator { id: Int @primary; code: Int @unique(name: \"by_name\"); }";

        (string, string)[] migrations =
        [
            ("base", "create module platform; create " + operators),
            (
                "handed",
                "create entity platform.Kept { id: Int @primary; code: Int @unique(name: \"by_name\"); } "
                    + "external "
                    + operators
            ),
        ];

        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();

        var report = await new MigrationApplier(postgres.DataSource, "1").ApplyAsync(
            Directory(migrations),
            allowDestructive: true
        );

        var sqliteReport = await sqlite.ApplyAsync(SqliteDirectory(migrations));

        await Assert.That(report.Refusal?.Message).Contains("two things have one name");
        await Assert.That(sqliteReport.Refusal?.Message).IsNull();

        await Assert
            .That(await postgres.RowsAsync("SELECT to_regclass('platform.operator') IS NOT NULL"))
            .IsEquivalentTo(["True"]);

        await Assert
            .That(
                await sqlite.RowsAsync(
                    "SELECT count(*) FROM sqlite_schema WHERE name = 'platform.operator'"
                )
            )
            .IsEquivalentTo(["1"]);
    }

    // With nothing pending, only the external tables are asked for, and a refused question is one of them.
    [Test]
    public async Task With_nothing_pending_a_question_that_the_database_refuses_is_a_refusal()
    {
        const string migration =
            "create module platform; external entity platform.Label { id: Int @primary; }";

        await using var database = await AppliedDatabase.CreateAsync();
        var role = $"asking_{Guid.NewGuid():N}";
        var name = new NpgsqlConnectionStringBuilder(database.ConnectionString).Database;

        await database.ExecuteAsync(
            "CREATE SCHEMA platform; CREATE TABLE platform.label (id integer PRIMARY KEY); "
                + $"CREATE ROLE {role} LOGIN PASSWORD 'asking' NOSUPERUSER; "
                + $"GRANT CREATE ON DATABASE \"{name}\" TO {role}; GRANT CREATE ON SCHEMA public TO {role}; "
                + $"GRANT USAGE ON SCHEMA platform TO {role}"
        );

        var connection = new NpgsqlConnectionStringBuilder(database.ConnectionString)
        {
            Username = role,
            Password = "asking",
        }.ConnectionString;

        await using var source = GoodbPostgres.CreateDataSource(connection);
        var applier = new MigrationApplier(source, "1");
        var directory = Directory(("base", migration));

        var first = await applier.ApplyAsync(directory);

        await database.ExecuteAsync(
            "REVOKE EXECUTE ON FUNCTION pg_catalog.to_regtype(text) FROM PUBLIC"
        );

        var second = await applier.ApplyAsync(directory);

        await Assert.That(first.Refusal).IsNull();
        await Assert.That(second.Refusal?.Code).IsEqualTo("ORM436");
        await Assert.That(second.Refusal!.Message).Contains("could not be asked");
        await Assert.That(second.Refusal.Message).Contains("to_regtype");
        await Assert.That(second.Applied).IsEmpty();
    }
}
