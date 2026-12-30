using Goodb.Abstractions.Providers;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Changes;
using Goodb.SourceGeneration.Migrations.Files;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.AppliedDatabase;

namespace Goodb.Providers.ConformanceTests;

/// <summary>031, piece G: the loop of <c>apply</c> and the history of a database.</summary>
public sealed class MigrationApplierConformanceTests
{
    private const string History =
        "SELECT coalesce(to_regclass('goodb.migration_history')::text, '')";

    // Of this database alone: the other tests of the server wait for locks of their own.
    private const string WaitingForALock =
        "SELECT count(*) FROM pg_locks l JOIN pg_stat_activity a ON a.pid = l.pid "
        + "WHERE NOT l.granted AND a.datname = current_database()";

    private const string TryingForTheLock =
        "SELECT count(*) FROM pg_stat_activity WHERE query LIKE 'SELECT pg_try_advisory_lock%' "
        + "AND datname = current_database() AND pid <> pg_backend_pid()";

    [Test]
    public async Task Pending_migrations_run_in_order_and_are_recorded_once()
    {
        await using var database = await CreateAsync();
        var first = Initial();
        var second = Migration(2, "fill", Sql("INSERT INTO app.item VALUES (1, 2);"));
        var applied = new List<string>();

        var report = await new MigrationApplier(database.DataSource, ToolVersion).ApplyAsync(
            HandMadeMigrations.Of([first, second]),
            onApplied: (x, _) => applied.Add(x)
        );

        await Assert.That(report.Refusal).IsNull();
        await Assert.That(report.Applied).IsEquivalentTo(["0001_create", "0002_fill"]);
        await Assert.That(applied).IsEquivalentTo(["0001_create", "0002_fill"]);

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT name, hash, position, tool_version, how, sql, applied_at > now() - interval '1 hour' "
                        + "FROM goodb.migration_history ORDER BY position"
                )
            )
            .IsEquivalentTo([
                $"create|{first.Hash.Value}|1|1.2.3|apply|{first.Sql}|True",
                $"fill|{second.Hash.Value}|2|1.2.3|apply|{second.Sql}|True",
            ]);

        var again = await database.ApplyAsync(first, second);

        await Assert.That(again.Refusal).IsNull();
        await Assert.That(again.Applied).IsEmpty();

        await Assert
            .That(await database.RowsAsync("SELECT * FROM app.item"))
            .IsEquivalentTo(["1|2"]);
    }

    [Test]
    public async Task Reading_the_history_takes_no_lock_and_creates_nothing()
    {
        await using var database = await CreateAsync();
        await using var holder = await database.DataSource.OpenAsync();
        await holder.BeginAsync();
        await holder.LockSchemaAsync();
        await using var session = await database.DataSource.OpenAsync();
        var history = PostgreSqlHistoryTable.Of(session, HistorySchema.Default);

        var none = await history.ReadAsync(session, CancellationToken.None);

        await Assert.That(none.IsThere).IsFalse();
        await Assert.That(none.Records).IsEmpty();
        await Assert.That(await database.RowsAsync(History)).IsEquivalentTo([""]);
    }

    [Test]
    public async Task A_record_is_written_and_forgotten()
    {
        await using var database = await CreateAsync();
        await using var session = await database.DataSource.OpenAsync();
        var history = PostgreSqlHistoryTable.Of(session, HistorySchema.Default);
        await history.CreateIfMissingAsync(session, CancellationToken.None);
        var migration = Initial();

        await history.RecordAsync(
            session,
            migration,
            RecordedBy.Marked,
            ToolVersion,
            CancellationToken.None
        );

        var read = (await history.ReadAsync(session, CancellationToken.None)).Records.Single();

        await Assert.That(read.Name.Value).IsEqualTo("create");
        await Assert.That(read.How).IsEqualTo(RecordedBy.Marked);
        // Nothing ran for a migration that is only marked.
        await Assert.That(read.Sql).IsEqualTo(string.Empty);

        await Assert
            .That(await history.ForgetAsync(session, "create", CancellationToken.None))
            .IsTrue();

        await Assert
            .That(await history.ForgetAsync(session, "create", CancellationToken.None))
            .IsFalse();
    }

    [Test]
    public async Task A_history_of_an_earlier_version_is_refused_and_left_as_it_is()
    {
        await using var database = await CreateAsync();

        await database.ExecuteAsync(
            "CREATE TABLE goodb_migration_history (id text PRIMARY KEY, name text NOT NULL, "
                + "content_hash text NOT NULL, applied_at timestamptz NOT NULL DEFAULT now()); "
                + "INSERT INTO goodb_migration_history VALUES ('1', 'create', 'x')"
        );

        var report = await database.ApplyAsync(Initial());

        await Assert.That(report.Refusal!.Code).IsEqualTo("ORM246");

        await Assert
            .That(await database.RowsAsync("SELECT coalesce(to_regclass('app.item')::text, '')"))
            .IsEquivalentTo([""]);
    }

    [Test]
    public async Task Rows_that_refuse_roll_the_migration_back_and_are_named()
    {
        await using var database = await CreateAsync();
        var first = Initial();
        await database.ApplyAsync(first);
        await database.ExecuteAsync("INSERT INTO app.item VALUES (1, NULL)");

        var second = Migration(2, "nothing", Sql("SELECT 1"));

        var third = Migration(
            3,
            "require",
            Sql("INSERT INTO app.item VALUES (2, 3)"),
            new RequireColumn(Item, "a")
        );

        var report = await database.ApplyAsync(first, second, third);

        var refusal = report.Refusal!;
        await Assert.That(report.Applied).IsEquivalentTo(["0002_nothing"]);
        await Assert.That(refusal.Code).IsEqualTo("ORM244");

        foreach (
            var part in new[]
            {
                "0003_require was not applied",
                "0003_require.goml(3)",
                "SELECT * FROM \"app\".\"item\" WHERE \"a\" IS NULL;",
                "23502",
                "ALTER TABLE \"app\".\"item\" ALTER COLUMN \"a\" SET NOT NULL",
                "Applied before it: 0002_nothing.",
            }
        )
        {
            await Assert.That(refusal.Message).Contains(part);
        }

        // Nothing of the third stays, not even the row that its first statement wrote.
        await Assert
            .That(await database.RowsAsync("SELECT id FROM app.item"))
            .IsEquivalentTo(["1"]);

        await Assert
            .That(await database.RecordedAsync())
            .IsEquivalentTo(["create|1|apply", "nothing|2|apply"]);
    }

    [Test]
    public async Task Any_other_failure_names_the_statement()
    {
        await using var database = await CreateAsync();

        var report = await database.ApplyAsync(
            Initial(),
            Migration(2, "broken", Sql("SELECT 1;\nSELECT nothing_like_this;"))
        );

        await Assert.That(report.Refusal!.Code).IsEqualTo("ORM251");
        await Assert.That(report.Refusal.Message).Contains("0002_broken.goml(2) failed with 42703");
        await Assert.That(report.Refusal.Message).Contains("SQL: SELECT nothing_like_this");
        await Assert.That(report.Refusal.Message).Contains("Applied before it: 0001_create.");
        await Assert.That(await database.RecordedAsync()).IsEquivalentTo(["create|1|apply"]);
    }

    [Test]
    public async Task A_failure_at_the_commit_names_the_migration()
    {
        await using var database = await CreateAsync();

        var deferred = Migration(
            1,
            "deferred",
            Sql(
                "CREATE TABLE p (id int PRIMARY KEY); "
                    + "CREATE TABLE c (p int REFERENCES p DEFERRABLE INITIALLY DEFERRED); INSERT INTO c VALUES (1)"
            )
        );

        var report = await database.ApplyAsync(deferred);

        await Assert.That(report.Refusal!.Code).IsEqualTo("ORM251");
        await Assert.That(report.Refusal.Message).Contains("0001_deferred was not applied");
        await Assert.That(report.Refusal.Message).Contains("23503");
    }

    [Test]
    public async Task A_migration_that_changed_or_lost_its_file_is_refused_before_anything_runs()
    {
        await using var database = await CreateAsync();
        var first = Initial();
        await database.ApplyAsync(first);
        var next = Migration(2, "next", Sql("CREATE TABLE never (id int)"));

        var changed = Prepared(
            1,
            "create",
            "edited",
            withoutTransaction: false,
            new CreateSchema("app")
        );

        var other = Prepared(
            1,
            "other",
            "other",
            withoutTransaction: false,
            new CreateSchema("app")
        );

        var renamed = Prepared(
            1,
            "renamed",
            "create",
            withoutTransaction: false,
            new CreateSchema("app")
        );

        var onChange = (await database.ApplyAsync(changed, next)).Refusal!;
        var onMissing = (await database.ApplyAsync(other, next)).Refusal!;
        var onRename = (await database.ApplyAsync(renamed, next)).Refusal!;

        await Assert.That(onChange.Code).IsEqualTo("ORM240");
        await Assert.That(onChange.Message).Contains("create was applied with another content");
        await Assert.That(onChange.Message).Contains("write a new migration for the change");
        await Assert
            .That(onChange.Message)
            .Contains(
                "Only for a file that was converted to a newer syntax and changes nothing else: from the last recorded "
                    + "migration back to the first converted one, forget every one with 'goodb migration mark <name> "
                    + "--forget', then mark each with 'goodb migration mark <name> --applied' in the order of the files, "
                    + "and run no 'apply' in between (guide: Upgrading Syntax In Applied Migrations)."
            );
        await Assert
            .That(onChange.Message)
            .Contains("Never for a real change: 'mark' runs nothing");
        await Assert.That(onMissing.Code).IsEqualTo("ORM241");
        await Assert.That(onMissing.Message).Contains("it is ahead of this directory");
        await Assert.That(onRename.Code).IsEqualTo("ORM241");
        await Assert.That(onRename.Message).Contains("goodb migration mark create --forget");
        await Assert.That(onRename.Message).Contains("goodb migration mark renamed --applied");

        await Assert
            .That(await database.RowsAsync("SELECT coalesce(to_regclass('never')::text, '')"))
            .IsEquivalentTo([""]);
    }

    [Test]
    public async Task A_drop_needs_to_be_allowed()
    {
        await using var database = await CreateAsync();
        var first = Initial();
        var drop = Migration(2, "drop_a", new DropColumn(Item, "a"));

        var refused = await database.ApplyAsync(first, drop);

        await Assert.That(refused.Applied).IsEquivalentTo(["0001_create"]);
        await Assert.That(refused.Refusal!.Code).IsEqualTo("ORM245");

        await Assert
            .That(refused.Refusal.Message)
            .IsEqualTo(
                "0002_drop_a drops column \"app\".\"item\".\"a\". Run again with --allow-destructive."
            );

        var allowed = await database.ApplyAsync(true, CancellationToken.None, first, drop);

        await Assert.That(allowed.Applied).IsEquivalentTo(["0002_drop_a"]);
    }

    [Test]
    public async Task Without_a_transaction_what_ran_stays_and_is_said()
    {
        await using var database = await CreateAsync();
        var first = Initial();
        await database.ApplyAsync(first);
        await database.ExecuteAsync("INSERT INTO app.item VALUES (1, 7), (2, 7)");

        var indexes = Prepared(
            2,
            "indexes",
            "indexes",
            withoutTransaction: true,
            Sql("CREATE INDEX CONCURRENTLY IF NOT EXISTS plain ON app.item (a)"),
            Sql("CREATE UNIQUE INDEX CONCURRENTLY one_a ON app.item (a)")
        );

        var report = await database.ApplyAsync(first, indexes);

        var refusal = report.Refusal!;
        await Assert.That(refusal.Code).IsEqualTo("ORM251");
        await Assert.That(refusal.Message).Contains("0002_indexes.goml(3) failed with 23505");

        await Assert
            .That(refusal.Message)
            .Contains("ran and stay: CREATE INDEX CONCURRENTLY IF NOT EXISTS plain");

        await Assert.That(refusal.Ran.Count).IsEqualTo(1);
        await Assert.That(await database.RecordedAsync()).IsEquivalentTo(["create|1|apply"]);

        // The failed build leaves an index that is not valid, which the person drops; the file runs from the top.
        await database.ExecuteAsync("DROP INDEX app.one_a; DELETE FROM app.item WHERE id = 2");
        var again = await database.ApplyAsync(first, indexes);

        await Assert.That(again.Refusal).IsNull();

        await Assert
            .That(await database.RecordedAsync())
            .IsEquivalentTo(["create|1|apply", "indexes|2|apply"]);
    }

    [Test]
    public async Task A_migration_without_a_transaction_takes_one_statement_in_each_sql_block()
    {
        Action[] refused =
        [
            () => Prepared(1, "two", "two", true, Sql("SELECT 1; SELECT 2")),
            () => Prepared(1, "other", "other", true, new CreateSchema("app")),
        ];

        foreach (var preparation in refused)
        {
            await Assert.That(preparation).Throws<ArgumentException>();
        }
    }

    [Test]
    public async Task A_second_apply_waits_and_then_has_nothing_to_do()
    {
        await using var database = await CreateAsync();
        var first = Initial();
        await database.ApplyAsync(first);
        var slow = Migration(2, "slow", Sql("INSERT INTO app.item VALUES (1, 1)"));

        await using var holder = await database.DataSource.OpenAsync();
        await holder.BeginAsync();

        await holder.ExecuteAsync(
            new AdmittedStatement(new("LOCK TABLE app.item IN EXCLUSIVE MODE"))
        );

        var one = Task.Run(() => database.ApplyAsync(first, slow));
        await database.WaitUntilAsync(WaitingForALock);
        var two = Task.Run(() => database.ApplyAsync(first, slow));
        await database.WaitUntilAsync(TryingForTheLock);

        await Assert.That(two.IsCompleted).IsFalse();

        await holder.RollbackAsync();

        await Assert.That((await one).Applied).IsEquivalentTo(["0002_slow"]);
        await Assert.That((await two).Applied).IsEmpty();
        await Assert.That((await two).Refusal).IsNull();

        await Assert
            .That(await database.RowsAsync("SELECT count(*) FROM app.item"))
            .IsEquivalentTo(["1"]);
    }

    [Test]
    public async Task A_concurrent_index_is_built_while_another_apply_waits()
    {
        await using var database = await CreateAsync();
        var first = Initial();
        await database.ApplyAsync(first);

        var index = Prepared(
            2,
            "index",
            "index",
            withoutTransaction: true,
            Sql("CREATE INDEX CONCURRENTLY item_a ON app.item (a)")
        );

        // The build waits for this transaction, and the second apply arrives while it does.
        await using var writer = await database.DataSource.OpenAsync();
        await writer.BeginAsync();
        await writer.ExecuteAsync(new AdmittedStatement(new("INSERT INTO app.item VALUES (1, 1)")));

        var one = Task.Run(() => database.ApplyAsync(first, index));
        await database.WaitUntilAsync(WaitingForALock);
        var two = Task.Run(() => database.ApplyAsync(first, index));
        await database.WaitUntilAsync(TryingForTheLock);
        await writer.CommitAsync();

        await Assert.That((await one).Refusal).IsNull();
        await Assert.That((await two).Refusal).IsNull();
        await Assert.That((await one).Applied).IsEquivalentTo(["0002_index"]);
    }

    // The failure that is reported has to be that of the migration, not that of the cleaning after it.
    [Test]
    [Arguments("pid <> pg_backend_pid()")]
    [Arguments("query LIKE 'INSERT INTO app.owner%'")]
    public async Task A_connection_that_is_lost_names_the_migration(string terminated)
    {
        await using var database = await CreateAsync();
        var first = Initial();
        await database.ApplyAsync(first);
        var insert = Migration(2, "insert", Sql("INSERT INTO app.owner VALUES (1)"));

        await using var holder = new NpgsqlConnection(database.ConnectionString + ";Pooling=false");
        await holder.OpenAsync();
        await using var holding = await holder.BeginTransactionAsync();
        await using var command = holder.CreateCommand();
        command.CommandText = "LOCK TABLE app.owner IN EXCLUSIVE MODE";
        await command.ExecuteNonQueryAsync();

        var applying = Task.Run(() => database.ApplyAsync(first, insert));
        await database.WaitUntilAsync(WaitingForALock);

        // Every other connection of the database, that of the lock included, or that of the migration alone.
        command.CommandText =
            "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = current_database() "
            + $"AND pid <> pg_backend_pid() AND {terminated}";

        await command.ExecuteNonQueryAsync();
        var report = await applying;

        await Assert.That(report.Refusal!.Code).IsEqualTo("ORM251");
        await Assert.That(report.Refusal.Message).Contains("0002_insert was not applied");
    }

    // The key of the lock is written in the provider and here: an EnsureCreated and an apply must not run at once.
    [Test]
    public async Task Apply_waits_for_who_holds_the_lock_of_the_schema()
    {
        await using var database = await CreateAsync();
        await using var holder = await database.DataSource.OpenAsync();
        await holder.BeginAsync();
        await holder.LockSchemaAsync();

        var apply = database.ApplyAsync(Initial());

        await database.WaitUntilAsync(TryingForTheLock);

        await Assert.That(apply.IsCompleted).IsFalse();

        await holder.CommitAsync();

        await Assert.That((await apply).Applied.Count).IsEqualTo(1);
    }

    [Test]
    public async Task Cancelled_in_the_middle_records_nothing()
    {
        await using var database = await CreateAsync();
        var first = Initial();
        await database.ApplyAsync(first);

        var both = Migration(
            2,
            "both",
            new AddColumn(
                Item,
                new("b", Goodb.SourceGeneration.Schema.GoodbType.From("Int"), false, false)
            ),
            Sql("INSERT INTO app.owner VALUES (1)")
        );

        await using var holder = await database.DataSource.OpenAsync();
        await holder.BeginAsync();

        await holder.ExecuteAsync(
            new AdmittedStatement(new("LOCK TABLE app.owner IN EXCLUSIVE MODE"))
        );

        using var cancellation = new CancellationTokenSource();

        var applying = Task.Run(() => database.ApplyAsync(false, cancellation.Token, first, both));
        await database.WaitUntilAsync(WaitingForALock);
        await cancellation.CancelAsync();

        await Assert.That(async () => await applying).Throws<OperationCanceledException>();

        await holder.RollbackAsync();

        await Assert.That(await database.RecordedAsync()).IsEquivalentTo(["create|1|apply"]);

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT count(*) FROM information_schema.columns WHERE table_name = 'item' AND column_name = 'b'"
                )
            )
            .IsEquivalentTo(["0"]);

        // The lock of the database was given up with it.
        await Assert
            .That((await database.ApplyAsync(first, both)).Applied)
            .IsEquivalentTo(["0002_both"]);
    }

    [Test]
    public async Task Cancelled_while_waiting_for_the_lock_applies_nothing()
    {
        await using var database = await CreateAsync();
        await using var holder = await database.DataSource.OpenAsync();
        await holder.BeginAsync();
        await holder.LockSchemaAsync();
        using var cancellation = new CancellationTokenSource();

        var applying = Task.Run(() => database.ApplyAsync(false, cancellation.Token, Initial()));
        await database.WaitUntilAsync(TryingForTheLock);
        await cancellation.CancelAsync();

        await Assert.That(async () => await applying).Throws<OperationCanceledException>();
        await Assert.That(await database.RowsAsync(History)).IsEquivalentTo([""]);
    }

    [Test]
    public async Task Strings_are_read_as_standard_whatever_the_database_says()
    {
        await using var database = await CreateAsync();
        var name = new NpgsqlConnectionStringBuilder(database.ConnectionString).Database;
        await database.ExecuteAsync($"ALTER DATABASE {name} SET standard_conforming_strings = off");
        NpgsqlConnection.ClearAllPools();

        var report = await database.ApplyAsync(
            Initial(),
            Migration(2, "slash", Sql("CREATE TABLE app.note AS SELECT 'a\\' AS text"))
        );

        await Assert.That(report.Refusal).IsNull();

        await Assert
            .That(await database.RowsAsync("SELECT length(text) FROM app.note"))
            .IsEquivalentTo(["2"]);
    }

    [Test]
    public async Task A_sql_block_that_changes_the_search_path_does_not_move_the_history()
    {
        await using var database = await CreateAsync();

        var report = await database.ApplyAsync(
            Initial(),
            Migration(2, "path", Sql("SET search_path TO app")),
            Migration(3, "after", Sql("SELECT 1"))
        );

        await Assert.That(report.Refusal).IsNull();

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT schemaname, (SELECT count(*) FROM goodb.migration_history) FROM pg_tables "
                        + "WHERE tablename = 'migration_history'"
                )
            )
            .IsEquivalentTo(["goodb|3"]);
    }

    [Test]
    public async Task Without_a_transaction_the_record_is_kept_where_the_history_is()
    {
        await using var database = await CreateAsync();

        var report = await database.ApplyAsync(
            Initial(),
            Prepared(2, "path", "path", withoutTransaction: true, Sql("SET search_path TO app"))
        );

        await Assert.That(report.Refusal).IsNull();

        await Assert
            .That(await database.RecordedAsync())
            .IsEquivalentTo(["create|1|apply", "path|2|apply"]);
    }
}
