using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Changes;
using Goodb.Provider.PostgreSql;
using Goodb.SourceGeneration.Ir;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.AppliedDatabase;

namespace Goodb.Providers.ConformanceTests;

/// <summary>031: what a migration that goes wrong does, and what is said of it.</summary>
public sealed class MigrationFailureConformanceTests
{
    // Longer than the 63 bytes of a name of PostgreSQL.
    private const string LongColumn =
        "a_column_whose_name_goes_on_and_on_until_it_is_longer_than_names_may_be";

    private const string UniquesOfT =
        "SELECT conname FROM pg_constraint WHERE conrelid = 'app.t'::regclass AND contype = 'u'";

    private const string Sleeping =
        "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() "
        + "AND wait_event = 'PgSleep'";

    private static readonly TableRef T = new("app", "t");

    [Test]
    [Arguments("INSERT INTO app.item VALUES (1, $1)")]
    [Arguments("INSERT INTO app.item SELECT 1, $1")]
    [Arguments("CREATE TABLE app.note AS SELECT $1 AS x")]
    [Arguments("UPDATE app.item SET a = $1 WHERE id > $2")]
    public async Task A_parameter_in_a_sql_block_fails_as_the_server_says_it(string statement)
    {
        await using var database = await CreateAsync();
        var first = Initial();
        await database.ApplyAsync(first);

        var report = await database.ApplyAsync(first, Migration(2, "parameter", Sql(statement)));

        await Assert.That(report.Refusal!.Code).IsEqualTo("ORM251");
        await Assert.That(report.Refusal.Message).Contains("$1");
        await Assert
            .That(await database.RowsAsync("SELECT count(*) FROM app.item"))
            .IsEquivalentTo(["0"]);
        await Assert.That(await database.RecordedAsync()).IsEquivalentTo(["create|1|apply"]);
    }

    // The server answers 08P01, of the class of the failures of a connection, which this one is not.
    [Test]
    public async Task A_parameter_without_a_transaction_is_not_a_lost_answer()
    {
        await using var database = await CreateAsync();
        var first = Initial();
        await database.ApplyAsync(first);
        var insert = Sql("INSERT INTO app.owner VALUES ($1)");

        var report = await database.ApplyAsync(
            first,
            Prepared(2, "parameter", "parameter", withoutTransaction: true, insert)
        );

        await Assert.That(report.Refusal!.Code).IsEqualTo("ORM251");
        await Assert
            .That(report.Refusal.Message)
            .Contains("a sql block is given no value for '$1'");
        await Assert.That(report.Refusal.Message).DoesNotContain("not known");
    }

    [Test]
    public async Task A_number_that_is_a_parameter_of_a_routine_or_a_text_is_kept()
    {
        await using var database = await CreateAsync();

        var report = await database.ApplyAsync(
            Initial(),
            Migration(
                2,
                "routines",
                Sql(
                    "CREATE FUNCTION app.atomic(int) RETURNS int LANGUAGE sql BEGIN ATOMIC SELECT 0; SELECT $1; END"
                ),
                Sql(
                    "CREATE OR REPLACE FUNCTION app.short(int) RETURNS int LANGUAGE sql RETURN $1 + 1"
                ),
                Sql("CREATE FUNCTION app.quoted(int) RETURNS int LANGUAGE sql AS $$ SELECT $1 $$"),
                Sql("PREPARE twice(int) AS SELECT $1 * 2"),
                Sql("CREATE TABLE app.note AS SELECT '$1' AS \"$2\" -- $3")
            )
        );

        await Assert.That(report.Refusal).IsNull();

        await Assert
            .That(await database.RowsAsync("SELECT app.atomic(7), app.short(7), app.quoted(7)"))
            .IsEquivalentTo(["7|8|7"]);

        await Assert
            .That(await database.RowsAsync("SELECT \"$2\" FROM app.note"))
            .IsEquivalentTo(["$1"]);
    }

    [Test]
    public async Task Removing_a_unique_over_a_column_that_is_not_there_removes_no_other()
    {
        await using var database = await CreateAsync();
        await CreateTAsync(database, "CONSTRAINT over_a UNIQUE (a)");

        var report = await database.ApplyAsync(Removal(["a", "missing"], "t_a_missing_key"));

        await Assert.That(report.Refusal!.Code).IsEqualTo("ORM251");
        await Assert.That(await database.RowsAsync(UniquesOfT)).IsEquivalentTo(["over_a"]);
    }

    [Test]
    public async Task A_unique_over_a_long_name_is_found_and_no_other_with_it()
    {
        await using var database = await CreateAsync();

        await CreateTAsync(
            database,
            $"CONSTRAINT over_a UNIQUE (a), CONSTRAINT older UNIQUE (a, {LongColumn})"
        );

        var report = await database.ApplyAsync(Removal(["a", LongColumn], "t_a_long_key"));

        await Assert.That(report.Refusal).IsNull();
        await Assert.That(await database.RowsAsync(UniquesOfT)).IsEquivalentTo(["over_a"]);
    }

    [Test]
    public async Task A_unique_that_a_foreign_key_depends_on_fails_to_be_removed_under_any_name()
    {
        await using var database = await CreateAsync();

        await CreateTAsync(
            database,
            "CONSTRAINT older UNIQUE (a); CREATE TABLE app.u (a int REFERENCES app.t (a))"
        );

        var report = await database.ApplyAsync(Removal(["a"], "t_a_key"));

        await Assert.That(report.Refusal!.Code).IsEqualTo("ORM251");
        await Assert.That(report.Refusal.Message).Contains("2BP01");
        // The history was made in the transaction of the migration, and went with it.
        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT coalesce(to_regclass('goodb.migration_history')::text, '')"
                )
            )
            .IsEquivalentTo([""]);

        await Assert.That(await database.RowsAsync(UniquesOfT)).IsEquivalentTo(["older"]);
    }

    [Test]
    public async Task A_foreign_key_to_a_table_that_is_gone_is_removed_if_it_is_there()
    {
        await using var database = await CreateAsync();
        var key = new ForeignKeyDef(
            "item_owner_fkey",
            new([new("a", "id")]),
            new("app", "gone")
        );

        var report = await database.ApplyAsync(
            Initial(),
            Migration(2, "drop_key", new DropForeignKey(Item, key))
        );

        await Assert.That(report.Refusal).IsNull();
    }

    [Test]
    public async Task A_script_of_a_migration_without_a_transaction_runs_once()
    {
        await using var database = await CreateAsync();

        var sequence = MigrationSequence.Of([
            Initial(),
            Prepared(
                2,
                "add",
                "add",
                withoutTransaction: true,
                Sql("INSERT INTO app.owner SELECT coalesce(max(id), 0) + 1 FROM app.owner")
            ),
        ]);

        await database.ApplyAsync(sequence.Migrations[0]);

        var script = MigrationScript
            .Write(PostgreSqlMigrationDatabase.Instance, sequence, ToolVersion, from: 2)
            .Script!;

        await database.RunWithPsqlAsync(script, stopsAtAnError: true);

        var errors = await database.RunWithPsqlAsync(script, stopsAtAnError: true);

        await Assert.That(errors).Contains("add is applied already");
        await Assert
            .That(await database.RowsAsync("SELECT id FROM app.owner"))
            .IsEquivalentTo(["1"]);
    }

    [Test]
    public async Task A_failure_says_its_code_once()
    {
        await using var database = await CreateAsync();

        var report = await database.ApplyAsync(
            Initial(),
            Migration(2, "twice", Sql("CREATE TABLE app.item (id int)"))
        );

        await Assert.That(report.Refusal!.Message).Contains("failed with 42P07: relation");
        await Assert.That(report.Refusal.Message).DoesNotContain("42P07: 42P07");
    }

    // The relay lets the commit reach the server and holds its answer, so the migration is committed and the client
    // never learns it.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task When_the_answer_of_a_commit_is_lost_the_record_is_looked_for(bool isLast)
    {
        await using var database = await CreateAsync();
        await using var relay = StallingRelay.To(database.ConnectionString);
        await using var dataSource = GoodbPostgres.CreateDataSource(
            relay.Through(database.ConnectionString)
        );
        await database.ApplyAsync(Initial());

        PreparedMigration[] migrations =
        [
            Initial(),
            SlowToCommit(),
            .. isLast ? [] : new[] { Migration(3, "after", Sql("SELECT 1")) },
        ];

        var applying = Task.Run(async () =>
            await new MigrationApplier(
                PostgreSqlMigrationDatabase.Instance,
                dataSource,
                ToolVersion
            ).ApplyAsync(HandMadeMigrations.Of(migrations))
        );

        await database.WaitUntilAsync(Sleeping);
        relay.Stall();
        await database.WaitUntilAsync(
            "SELECT count(*) FROM goodb.migration_history WHERE name = 'slow'"
        );
        relay.Cut();
        var report = await applying;

        await Assert.That(report.Applied).IsEquivalentTo(["0002_slow"]);

        if (isLast)
        {
            await Assert.That(report.Refusal).IsNull();

            return;
        }

        await Assert.That(report.Refusal!.Code).IsEqualTo("ORM251");
        await Assert.That(report.Refusal.Message).Contains("0002_slow is applied");
        await Assert.That(report.Refusal.Message).DoesNotContain("0002_slow was not applied");
    }

    [Test]
    public async Task When_the_record_is_not_there_it_is_not_known_whether_it_was_applied()
    {
        await using var database = await CreateAsync();
        await database.ApplyAsync(Initial());

        var applying = Task.Run(() => database.ApplyAsync(Initial(), SlowToCommit()));
        await database.WaitUntilAsync(Sleeping);

        await database.ExecuteAsync(
            "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = current_database() "
                + "AND wait_event = 'PgSleep'"
        );

        var report = await applying;

        await Assert.That(report.Applied).IsEmpty();
        await Assert.That(report.Refusal!.Code).IsEqualTo("ORM251");
        await Assert
            .That(report.Refusal.Message)
            .Contains("It is not known whether 0002_slow was applied");
        await Assert.That(report.Refusal.Message).DoesNotContain("was not applied");
    }

    [Test]
    public async Task Cancelling_a_migration_without_a_transaction_says_what_ran()
    {
        await using var database = await CreateAsync();
        var first = Initial();
        await database.ApplyAsync(first);

        var slow = Prepared(
            2,
            "slow",
            "slow",
            withoutTransaction: true,
            Sql("INSERT INTO app.owner VALUES (1)"),
            Sql("SELECT pg_sleep(30)"),
            Sql("INSERT INTO app.owner VALUES (2)")
        );

        using var cancellation = new CancellationTokenSource();
        var applying = Task.Run(() => database.ApplyAsync(false, cancellation.Token, first, slow));
        await database.WaitUntilAsync(Sleeping);
        await cancellation.CancelAsync();

        var cancelled = await Assert
            .That(async () => await applying)
            .Throws<OperationCanceledException>();

        await Assert.That(cancelled!.Message).Contains("0002_slow");
        await Assert
            .That(cancelled.Message)
            .Contains("ran and stay: INSERT INTO app.owner VALUES (1)");
        await Assert.That(cancelled.Message).Contains("SELECT pg_sleep(30)");
        await Assert.That(cancelled.Message).DoesNotContain("VALUES (2)");
    }

    [Test]
    public async Task A_statement_without_an_answer_may_have_taken_effect_and_that_is_said()
    {
        await using var database = await CreateAsync();
        var first = Initial();
        await database.ApplyAsync(first);

        var slow = Prepared(
            2,
            "slow",
            "slow",
            withoutTransaction: true,
            Sql("SELECT pg_sleep(30)")
        );
        var applying = Task.Run(() => database.ApplyAsync(first, slow));
        await database.WaitUntilAsync(Sleeping);
        await TerminateSleepingAsync(database);
        var report = await applying;

        await Assert.That(report.Refusal!.Code).IsEqualTo("ORM251");
        await Assert.That(report.Refusal.Message).Contains("Whether it took effect is not known");
    }

    [Test]
    public async Task When_the_record_without_a_transaction_is_lost_what_ran_is_said()
    {
        await using var database = await CreateAsync();
        var first = Initial();
        await database.ApplyAsync(first);

        // The record waits, and its connection is closed while it does.
        await database.ExecuteAsync(
            "CREATE FUNCTION public.wait() RETURNS trigger LANGUAGE plpgsql AS "
                + "$$ BEGIN PERFORM pg_sleep(30); RETURN NEW; END $$; "
                + "CREATE TRIGGER waits BEFORE INSERT ON goodb.migration_history "
                + "FOR EACH ROW EXECUTE FUNCTION public.wait()"
        );

        var insert = Prepared(
            2,
            "insert",
            "insert",
            withoutTransaction: true,
            Sql("INSERT INTO app.owner VALUES (1)")
        );

        var applying = Task.Run(() => database.ApplyAsync(first, insert));
        await database.WaitUntilAsync(Sleeping);
        await TerminateSleepingAsync(database);
        var report = await applying;

        await Assert.That(report.Refusal!.Code).IsEqualTo("ORM251");
        await Assert
            .That(report.Refusal.Message)
            .Contains("It is not known whether 0002_insert is recorded");

        await Assert
            .That(report.Refusal.Message)
            .Contains("ran and stay: INSERT INTO app.owner VALUES (1)");

        await Assert.That(report.Refusal.Ran.Count).IsEqualTo(1);
    }

    [Test]
    public async Task Without_a_transaction_a_lock_given_up_stops_the_file_where_it_is()
    {
        await using var database = await CreateAsync();
        var first = Initial();
        await database.ApplyAsync(first);

        var unlocks = Prepared(
            2,
            "unlocks",
            "unlocks",
            withoutTransaction: true,
            Sql("SELECT pg_advisory_unlock_all()"),
            Sql("INSERT INTO app.owner VALUES (1)")
        );

        var report = await database.ApplyAsync(first, unlocks);

        await Assert.That(report.Refusal!.Code).IsEqualTo("ORM251");
        await Assert.That(report.Refusal.Message).Contains("lock of the database");
        await Assert.That(report.Refusal.Message).Contains("connection pooler in transaction mode");
        await Assert.That(report.Refusal.Message).Contains("take that out of the file");
        await Assert
            .That(report.Refusal.Message)
            .Contains("ran and stay: SELECT pg_advisory_unlock_all()");
        await Assert.That(await database.RowsAsync("SELECT id FROM app.owner")).IsEmpty();
        await Assert.That(await database.RecordedAsync()).IsEquivalentTo(["create|1|apply"]);
    }

    [Test]
    public async Task A_script_waits_for_the_lock_longer_than_a_statement_may_take()
    {
        await using var database = await CreateAsync();
        var name = new NpgsqlConnectionStringBuilder(database.ConnectionString).Database;
        await using var holder = await database.DataSource.OpenAsync();
        await holder.BeginAsync();
        await holder.LockSchemaAsync();
        await database.ExecuteAsync($"ALTER DATABASE {name} SET statement_timeout = '300ms'");

        var script = MigrationScript
            .Write(
                PostgreSqlMigrationDatabase.Instance,
                MigrationSequence.Of([Initial()]),
                ToolVersion
            )
            .Script!;

        var scripted = Task.Run(() => database.RunWithPsqlAsync(script, stopsAtAnError: true));
        await Task.Delay(TimeSpan.FromSeconds(1.5));
        await holder.CommitAsync();

        await Assert.That(await scripted).IsEqualTo(string.Empty);
    }

    private static Task TerminateSleepingAsync(AppliedDatabase database) =>
        database.ExecuteAsync(
            "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = current_database() "
                + "AND wait_event = 'PgSleep'"
        );

    [Test]
    public async Task When_the_server_cannot_be_asked_the_record_is_not_said_to_be_missing()
    {
        await using var database = await CreateAsync();
        await using var relay = StallingRelay.To(database.ConnectionString);

        await using var dataSource = GoodbPostgres.CreateDataSource(
            relay.Through(database.ConnectionString) + ";Timeout=3"
        );

        await database.ApplyAsync(Initial());

        var applying = Task.Run(async () =>
            await new MigrationApplier(
                PostgreSqlMigrationDatabase.Instance,
                dataSource,
                ToolVersion
            ).ApplyAsync(HandMadeMigrations.Of([Initial(), SlowToCommit()]))
        );

        await database.WaitUntilAsync(Sleeping);
        relay.Close();
        var report = await applying;

        await Assert.That(report.Refusal!.Code).IsEqualTo("ORM251");
        await Assert
            .That(report.Refusal.Message)
            .Contains("It is not known whether 0002_slow was applied");
        await Assert.That(report.Refusal.Message).Contains("could not be read");
        await Assert.That(report.Refusal.Message).DoesNotContain("is not there");
    }

    // Its deferred trigger keeps the commit waiting.
    private static PreparedMigration SlowToCommit() =>
        Migration(
            2,
            "slow",
            Sql(
                "CREATE TABLE public.slow (n int); "
                    + "CREATE FUNCTION public.wait() RETURNS trigger LANGUAGE plpgsql AS "
                    + "$$ BEGIN PERFORM pg_sleep(2); RETURN NULL; END $$; "
                    + "CREATE CONSTRAINT TRIGGER waits AFTER INSERT ON public.slow DEFERRABLE INITIALLY DEFERRED "
                    + "FOR EACH ROW EXECUTE FUNCTION public.wait(); INSERT INTO public.slow VALUES (1)"
            )
        );

    private static async Task CreateTAsync(AppliedDatabase database, string constraints) =>
        await database.ExecuteAsync(
            $"CREATE SCHEMA app; CREATE TABLE app.t (a int, {LongColumn} int, {constraints.Replace("; CREATE", "); CREATE", StringComparison.Ordinal)}"
                + (constraints.Contains("; CREATE", StringComparison.Ordinal) ? "" : ")")
        );

    private static PreparedMigration Removal(string[] columns, string name) =>
        Migration(
            1,
            "remove",
            new DropConstraint(T, new ConstraintDef(ConstraintIrKind.Unique, columns, null, name))
        );
}
