using System.Data.Common;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;
using Goodb.Core.Persistence;
using Goodb.Core.Persistence.Logging;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.Catalog;
using Goodb.Providers.ConformanceTests.Schema.Isolation;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>The log of the SQL (050), asserted identically on PostgreSQL and SQLite.</summary>
public sealed class LoggingConformanceTests
{
    private const string CountToThree = "SELECT 1 UNION ALL SELECT 2 UNION ALL SELECT 3";

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_statement_that_ended_is_one_debug_entry_without_values(string provider)
    {
        await using var scene = await Scene.CreateAsync(provider);
        await using var session = await scene.Factory.OpenSessionAsync();

        await session.CreateWidget(Guid.NewGuid(), "private-name", 7);

        var entry = scene.Log.Entries.Single();
        await Assert.That(entry.Category).IsEqualTo(SqlLogEvents.Category);
        await Assert.That(entry.Level).IsEqualTo(LogLevel.Debug);
        await Assert.That(entry.Event.Name).IsNotNull();
        await Assert.That(entry.Sql).Contains("INSERT");
        await Assert.That(entry.Rows).IsEqualTo(1);
        await Assert.That((double)entry.Properties["ElapsedMilliseconds"]!).IsGreaterThan(0d);
        await Assert.That(entry.Parameters).IsEqualTo(Positions(provider, "?", "?", "?"));
        await Assert.That(entry.Message).Contains(entry.Sql);
        await Assert.That(entry.Message).DoesNotContain("private-name");
        await Assert.That(entry.Properties.Values.Any(x => Equals(x, "private-name"))).IsFalse();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Values_are_written_when_asked_for_and_bound_as_without_the_log(
        string provider
    )
    {
        await using var scene = await Scene.CreateAsync(provider, values: true);
        await using var session = await scene.Factory.OpenSessionAsync();
        var id = Guid.NewGuid();

        await session.CreateWidget(id, "ada", 7);

        var entry = scene.Log.Entries.Single();
        await Assert.That(entry.Parameters).IsEqualTo(Positions(provider, $"{id}", "'ada'", "7"));

        var stored = await session.GetAsync(new WidgetKey(id));
        await Assert.That(stored!.Name).IsEqualTo("ada");
        await Assert.That(stored.Quantity).IsEqualTo(7);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_read_to_its_end_says_the_rows_it_read(string provider)
    {
        await using var scene = await Scene.CreateAsync(provider);
        await using var db = await scene.DataSource.OpenAsync();

        var rows = await ReadAsync(db, CountToThree);

        var entry = scene.Log.Entries.Single();
        await Assert.That(rows).IsEquivalentTo([1, 2, 3]);
        await Assert.That(entry.Event.Id).IsEqualTo(SqlLogEvents.StatementExecuted);
        await Assert.That(entry.Rows).IsEqualTo(3);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_read_stopped_early_is_one_entry_that_says_so(string provider)
    {
        await using var scene = await Scene.CreateAsync(provider);
        await using var db = await scene.DataSource.OpenAsync();

        await foreach (
            var _ in db.QueryAsync(
                new AdmittedStatement(new PreparedStatement(CountToThree)),
                ReadInt
            )
        )
        {
            break;
        }

        var entry = scene.Log.Entries.Single();
        await Assert.That(entry.Level).IsEqualTo(LogLevel.Debug);
        await Assert.That(entry.Event.Id).IsEqualTo(SqlLogEvents.StatementStopped);
        await Assert.That(entry.Rows).IsEqualTo(1);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_query_that_is_never_read_logs_nothing(string provider)
    {
        await using var scene = await Scene.CreateAsync(provider);
        await using var db = await scene.DataSource.OpenAsync();

        var rows = db.QueryAsync(
            new AdmittedStatement(new PreparedStatement(CountToThree)),
            ReadInt
        );

        await using (var unread = rows.GetAsyncEnumerator()) { }

        await Assert.That(scene.Log.Entries).IsEmpty();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Each_enumeration_of_a_query_is_a_statement_of_its_own(string provider)
    {
        await using var scene = await Scene.CreateAsync(provider);
        await using var db = await scene.DataSource.OpenAsync();

        var rows = db.QueryAsync(
            new AdmittedStatement(new PreparedStatement(CountToThree)),
            ReadInt
        );

        await foreach (var _ in rows) { }
        await foreach (var _ in rows) { }

        await Assert.That(scene.Log.Entries.Count).IsEqualTo(2);
        await Assert.That(scene.Log.Entries[1].Rows).IsEqualTo(3);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_write_that_fails_is_one_error_with_its_exception(string provider)
    {
        await using var scene = await Scene.CreateAsync(provider);
        await using var session = await scene.Factory.OpenSessionAsync();
        var id = Guid.NewGuid();
        await session.CreateWidget(id, "first", 1);
        scene.Log.Clear();

        var thrown = await CaughtAsync(() => session.CreateWidget(id, "second", 2).AsTask());

        var entry = scene.Log.Entries.Single();
        await Assert.That(entry.Level).IsEqualTo(LogLevel.Error);
        await Assert.That(entry.Event.Id).IsEqualTo(SqlLogEvents.StatementFailed);
        await Assert.That(entry.Exception).IsSameReferenceAs(thrown);
        await Assert.That(entry.Sql).Contains("INSERT");
        await Assert.That(entry.Properties.ContainsKey("ElapsedMilliseconds")).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_read_that_fails_is_one_error(string provider)
    {
        await using var scene = await Scene.CreateAsync(provider);
        await using var db = await scene.DataSource.OpenAsync();

        var thrown = await CaughtAsync(() => ReadAsync(db, "SELECT x FROM no_such_table"));

        var entry = scene.Log.Entries.Single();
        await Assert.That(entry.Level).IsEqualTo(LogLevel.Error);
        await Assert.That(entry.Exception).IsSameReferenceAs(thrown);
        await Assert.That(entry.Rows).IsEqualTo(0);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_row_that_cannot_be_materialized_is_the_failure_of_the_statement(
        string provider
    )
    {
        await using var scene = await Scene.CreateAsync(provider);
        await using var db = await scene.DataSource.OpenAsync();

        var rows = db.QueryAsync(
            new AdmittedStatement(new PreparedStatement(CountToThree)),
            static reader =>
                reader.GetValue<int>(0) == 2
                    ? throw new FormatException("second row")
                    : reader.GetValue<int>(0)
        );

        await CaughtAsync(async () =>
        {
            await foreach (var _ in rows) { }
        });

        var entry = scene.Log.Entries.Single();
        await Assert.That(entry.Level).IsEqualTo(LogLevel.Error);
        await Assert.That(entry.Exception).IsTypeOf<FormatException>();
        await Assert.That(entry.Rows).IsEqualTo(1);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_statement_cancelled_by_the_caller_is_not_an_error(string provider)
    {
        await using var scene = await Scene.CreateAsync(provider);
        await using var db = await scene.DataSource.OpenAsync();
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await CaughtAsync(() =>
            db.ExecuteAsync(
                    new AdmittedStatement(new PreparedStatement("SELECT 1")),
                    cancellation.Token
                )
                .AsTask()
        );

        // The token of the enumeration too, which the call did not have.
        await CaughtAsync(async () =>
        {
            var rows = db.QueryAsync(
                new AdmittedStatement(new PreparedStatement(CountToThree)),
                ReadInt
            );

            await foreach (var _ in rows.WithCancellation(cancellation.Token)) { }
        });

        await Assert
            .That(scene.Log.Entries.Select(x => (x.Level, x.Event.Id)))
            .IsEquivalentTo([
                (LogLevel.Debug, SqlLogEvents.StatementCancelled),
                (LogLevel.Debug, SqlLogEvents.StatementCancelled),
            ]);
    }

    // The provider refuses to be disposed while it reads. The statement goes on, and its entry says how it ended.
    [Test]
    public async Task A_disposal_refused_while_a_row_is_read_is_not_how_the_statement_ended()
    {
        await using var scene = await Scene.CreateAsync("postgres");
        await using var db = await scene.DataSource.OpenAsync();

        var rows = db.QueryAsync(
                new AdmittedStatement(new PreparedStatement("SELECT 7 FROM pg_sleep(0.5)")),
                static reader => reader.GetValue<int>(0)
            )
            .GetAsyncEnumerator();

        var reading = rows.MoveNextAsync().AsTask();

        await CaughtAsync(() => rows.DisposeAsync().AsTask());

        await Assert.That(scene.Log.Entries).IsEmpty();
        await Assert.That(await reading).IsTrue();
        await rows.DisposeAsync();

        var entry = scene.Log.Entries.Single();
        await Assert.That(entry.Event.Id).IsEqualTo(SqlLogEvents.StatementStopped);
        await Assert.That(entry.Rows).IsEqualTo(1);
    }

    [Test]
    public async Task A_statement_cancelled_while_the_server_runs_it_is_not_an_error()
    {
        await using var scene = await Scene.CreateAsync("postgres");
        await using var db = await scene.DataSource.OpenAsync();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        var thrown = await CaughtAsync(() =>
            db.ExecuteAsync(
                    new AdmittedStatement(new PreparedStatement("SELECT pg_sleep(30)")),
                    cancellation.Token
                )
                .AsTask()
        );

        var entry = scene.Log.Entries.Single();
        await Assert.That(thrown).IsAssignableTo<OperationCanceledException>();
        await Assert.That(entry.Level).IsEqualTo(LogLevel.Debug);
        await Assert.That(entry.Event.Id).IsEqualTo(SqlLogEvents.StatementCancelled);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Begin_commit_and_rollback_are_debug_entries(string provider)
    {
        await using var scene = await Scene.CreateAsync(provider);
        await using var session = await scene.Factory.OpenSessionAsync();

        await using (var transaction = await session.BeginTransactionAsync())
        {
            await transaction.CommitAsync();
        }

        await using (var transaction = await session.BeginTransactionAsync()) { }

        await Assert
            .That(scene.Log.Entries.Select(x => (x.Level, x.Event.Id)))
            .IsEquivalentTo([
                (LogLevel.Debug, SqlLogEvents.TransactionBegun),
                (LogLevel.Debug, SqlLogEvents.TransactionCommitted),
                (LogLevel.Debug, SqlLogEvents.TransactionBegun),
                (LogLevel.Debug, SqlLogEvents.TransactionRolledBack),
            ]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_begin_that_fails_is_an_error(string provider)
    {
        await using var scene = await Scene.CreateAsync(provider);
        await using var db = await scene.DataSource.OpenAsync();
        await db.BeginAsync();
        scene.Log.Clear();

        var thrown = await CaughtAsync(() => db.BeginAsync().AsTask());

        var entry = scene.Log.Entries.Single();
        await Assert.That(entry.Level).IsEqualTo(LogLevel.Error);
        await Assert.That(entry.Event.Id).IsEqualTo(SqlLogEvents.TransactionFailed);
        await Assert.That(entry.Exception).IsSameReferenceAs(thrown);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_creation_of_the_schema_is_logged_over_a_data_source_with_options(
        string provider
    )
    {
        await using var scene = await Scene.CreateAsync(provider);

        if (provider == "postgres")
        {
            await GoodbPostgres.EnsureCreatedAsync(scene.DataSource);
        }
        else
        {
            await GoodbSqlite.EnsureCreatedAsync(scene.DataSource);
        }

        var events = scene.Log.Entries.Select(x => x.Event.Id).ToList();
        await Assert.That(events).Contains(SqlLogEvents.SchemaLocked);
        await Assert.That(events).Contains(SqlLogEvents.TransactionCommitted);

        await Assert
            .That(
                scene.Log.Entries.Any(x =>
                    x.Properties.TryGetValue("Sql", out var sql)
                    && ((string)sql!).Contains("CREATE TABLE")
                )
            )
            .IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Without_debug_a_failure_still_names_its_parameters(string provider)
    {
        await using var scene = await Scene.CreateAsync(provider, true, LogLevel.Information);
        await using var session = await scene.Factory.OpenSessionAsync();
        var id = Guid.NewGuid();
        await session.CreateWidget(id, "first", 1);

        await CaughtAsync(() => session.CreateWidget(id, "second", 2).AsTask());

        var entry = scene.Log.Entries.Single();
        await Assert.That(entry.Level).IsEqualTo(LogLevel.Error);
        await Assert
            .That(entry.Parameters)
            .IsEqualTo(Positions(provider, $"{id}", "'second'", "2"));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task With_the_level_off_nothing_is_written(string provider)
    {
        await using var scene = await Scene.CreateAsync(provider, true, LogLevel.None);
        await using var session = await scene.Factory.OpenSessionAsync();
        var id = Guid.NewGuid();
        await session.CreateWidget(id, "first", 1);

        await CaughtAsync(() => session.CreateWidget(id, "second", 2).AsTask());

        await Assert.That(scene.Log.Entries).IsEmpty();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Long_text_is_cut_and_its_length_said(string provider)
    {
        await using var scene = await Scene.CreateAsync(provider, values: true);
        await using var session = await scene.Factory.OpenSessionAsync();

        await session.CreateWidget(Guid.NewGuid(), new string('a', 5000), 1);

        var parameters = scene.Log.Entries.Single().Parameters;
        await Assert.That(parameters).Contains($"'{new string('a', 200)}…' (5000 characters)");
        await Assert.That(parameters).DoesNotContain(new string('a', 201));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Each_kind_of_value_is_written_as_the_guide_says(string provider)
    {
        await using var scene = await Scene.CreateAsync(provider, values: true);
        await using var db = await scene.DataSource.OpenAsync();
        var placeholder = provider == "postgres" ? "$" : "@p";
        var sql = $"SELECT {placeholder}1, {placeholder}2, {placeholder}3, {placeholder}4";
        var bytes = Enumerable.Range(0, 300).Select(x => (byte)x).ToArray();

        var statement = new PreparedStatement(
            sql,
            writer =>
            {
                writer.Write<string?>(1, null);
                writer.Write(2, bytes);
                writer.WriteList(3, (IReadOnlyList<int>)[1, 2, 3]);
                writer.WriteList(4, (IReadOnlyList<int>)Enumerable.Range(0, 1000).ToList());
            }
        );

        await db.ExecuteAsync(new AdmittedStatement(statement));

        var parameters = scene.Log.Entries.Single().Parameters;
        var hex = Convert.ToHexString(bytes.AsSpan(0, 100));

        await Assert.That(parameters).Contains($"{placeholder}1=null");
        await Assert.That(parameters).Contains($"{placeholder}2=0x{hex}… (300 bytes)");
        await Assert.That(parameters).Contains($"{placeholder}3=[1, 2, 3]");
        await Assert.That(parameters).Contains("… (1000 items)");
        await Assert.That(parameters.Length).IsLessThan(800);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Json_is_written_as_its_text(string provider)
    {
        await using var scene = await Scene.CreateAsync(provider, values: true);
        await using var session = await scene.Factory.OpenSessionAsync();

        await session.CreateDocument(Guid.NewGuid(), """{"a":1}""");

        await Assert.That(scene.Log.Entries.Single().Parameters).Contains("""{"a":1}""");
    }

    [Test]
    public async Task The_data_source_of_the_application_logs_too()
    {
        await using var scene = await Scene.CreateAsync("postgres");
        await using var driver = new NpgsqlDataSourceBuilder(scene.ConnectionString).Build();

        await using var factory = GoodbPostgres.CreateSessionFactory(
            driver,
            scene.Log.ForPostgreSql()
        );

        await using var session = await factory.OpenSessionAsync();

        await session.CreateWidget(Guid.NewGuid(), "a", 1);

        await Assert.That(scene.Log.Entries.Count).IsEqualTo(1);
    }

    [Test]
    public async Task A_configured_SQLite_connection_logs_too()
    {
        await using var scene = await Scene.CreateAsync("sqlite");
        var configured = 0;

        await using var factory = GoodbSqlite.CreateSessionFactory(
            scene.ConnectionString,
            scene.Log.ForSqlite() with
            {
                ConfigureConnection = _ => configured++,
            }
        );

        await using var session = await factory.OpenSessionAsync();

        await session.CreateWidget(Guid.NewGuid(), "a", 1);

        await Assert.That(configured).IsEqualTo(1);
        await Assert.That(scene.Log.Entries.Count).IsEqualTo(1);
    }

    [Test]
    public async Task Without_a_logger_nothing_is_wrapped()
    {
        const string connectionString = "Data Source=:memory:";
        await using var plain = GoodbSqlite.CreateDataSource(connectionString);

        await using var configured = GoodbSqlite.CreateDataSource(
            connectionString,
            new SqliteOptions()
        );

        await Assert.That(configured.GetType()).IsEqualTo(plain.GetType());
    }

    [Test]
    public async Task PostgreSQL_leaves_the_values_of_a_refused_row_out_of_its_exception_by_default()
    {
        const string secret = "secret@x.io";
        await using var scene = await Scene.CreateAsync("postgres");
        var detailed = scene.ConnectionString + ";Include Error Detail=true";

        await Assert.That(await RefusedRowAsync(scene.ConnectionString)).DoesNotContain(secret);
        await Assert.That(await RefusedRowAsync(detailed)).Contains(secret);

        async Task<string> RefusedRowAsync(string connectionString)
        {
            scene.Log.Clear();

            await using var factory = GoodbPostgres.CreateSessionFactory(
                connectionString,
                scene.Log.ForPostgreSql()
            );

            await using var session = await factory.OpenSessionAsync();

            await CaughtAsync(async () =>
            {
                await session.CreateAccount(Guid.NewGuid(), secret[..10]);
                await session.CreateAccount(Guid.NewGuid(), secret[..10]);
            });

            var error = scene.Log.Entries.Single(x => x.Level == LogLevel.Error);

            return (error.Exception!.ToString() + error.Message).Replace(secret[..10], secret);
        }
    }

    [Test]
    public async Task PostgreSQL_quotes_in_its_message_a_value_it_cannot_read()
    {
        await using var scene = await Scene.CreateAsync("postgres");
        await using var db = await scene.DataSource.OpenAsync();

        var statement = new PreparedStatement(
            "SELECT CAST($1 AS integer)",
            writer => writer.Write(1, "secret-value")
        );

        await CaughtAsync(() => db.ExecuteAsync(new AdmittedStatement(statement)).AsTask());

        var entry = scene.Log.Entries.Single();
        await Assert.That(entry.Exception!.Message).Contains("secret-value");
        await Assert.That(entry.Message).DoesNotContain("secret-value");
    }

    // The provider is handed a copy that notes the parameters, which must say of itself what the statement says. Every
    // property is compared, so that one added to the statement and left out of the copy fails here.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task The_provider_receives_a_statement_that_says_the_same(bool mayTakeLong)
    {
        await using var scene = await Scene.CreateAsync("sqlite");

        var received = new ReceivedStatements(GoodbSqlite.CreateDataSource(scene.ConnectionString));

        await using var dataSource = ConfiguredDataSource.Over(
            () => received,
            GoodbSqlite.Dialect,
            scene.Log.ForSqlite()
        );

        await using var db = await dataSource.OpenAsync();

        var table = new PolicedTable(
            "a.b",
            "A",
            "p",
            HoldsEverywhere: true,
            typeof(object),
            "goodb: c"
        );

        var sent = new PreparedStatement("SELECT @p1", writer => writer.Write(1, 1))
        {
            MayTakeLong = mayTakeLong,
            LocksRows = mayTakeLong,
            UnitReadsSessionValues = mayTakeLong,
            PolicedTables = [table],
            PolicedCommands = [new TableCommands(table, PolicyCommands.Select)],
            DuplicateKeyInList = mayTakeLong
                ? static cause => new DuplicateKeyInListException(
                    "a.B",
                    ["id"],
                    innerException: cause
                )
                : null,
        };

        var left = new TableLeftToRole[] { new(table, "refused") };

        await db.ExecuteAsync(new AdmittedStatement(sent, left));

        // Without it the role would not be asked for (065).
        await Assert.That(received.Admitted.Single().TablesLeftToRole).IsSameReferenceAs(left);

        // A new property left at its default would compare equal though the copy dropped it, so each one that can be set
        // has to be set above.
        if (mayTakeLong)
        {
            var bare = new PreparedStatement("");

            foreach (
                var property in typeof(PreparedStatement).GetProperties().Where(x => x.CanWrite)
            )
            {
                await Assert.That(property.GetValue(sent)).IsNotEqualTo(property.GetValue(bare));
            }
        }

        foreach (var property in typeof(PreparedStatement).GetProperties())
        {
            if (property.Name != nameof(PreparedStatement.BindParameters))
            {
                await Assert
                    .That(property.GetValue(received.Statements.Single()))
                    .IsEqualTo(property.GetValue(sent));
            }
        }
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_connection_that_does_not_open_is_an_error(string provider)
    {
        var log = new RecordedLog(LogLevel.Error);

        await using var dataSource =
            provider == "postgres"
                ? GoodbPostgres.CreateDataSource(
                    "Host=127.0.0.1;Port=1;Username=nobody;Password=secret-value",
                    log.ForPostgreSql()
                )
                : GoodbSqlite.CreateDataSource(
                    $"Data Source={Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "none.sqlite")}",
                    log.ForSqlite()
                );

        var thrown = await CaughtAsync(() => dataSource.OpenAsync().AsTask());

        var entry = log.Entries.Single();
        await Assert.That(entry.Event.Id).IsEqualTo(SqlLogEvents.ConnectionFailed);
        await Assert.That(entry.Level).IsEqualTo(LogLevel.Error);
        await Assert.That(entry.Exception).IsSameReferenceAs(thrown);
        await Assert.That(entry.Exception!.ToString()).DoesNotContain("secret-value");
    }

    [Test]
    public async Task A_connection_that_the_caller_gives_up_is_no_error()
    {
        await using var scene = await Scene.CreateAsync("postgres");

        await CaughtAsync(() =>
            scene.DataSource.OpenAsync(new CancellationToken(canceled: true)).AsTask()
        );

        var entry = scene.Log.Entries.Single();
        await Assert.That(entry.Event.Id).IsEqualTo(SqlLogEvents.ConnectionCancelled);
        await Assert.That(entry.Level).IsEqualTo(LogLevel.Debug);
    }

    // What the log puts around a session has to let the values of the session and the check of the policies through (041).
    [Test]
    [Arguments(LogLevel.Debug)]
    [Arguments(LogLevel.Error)]
    [Arguments(LogLevel.None)]
    public async Task The_log_keeps_the_tenants_apart(LogLevel level)
    {
        var log = new RecordedLog(level);
        await using var school = await IsolatedSchool.CreateAsync(log.ForPostgreSql(values: true));
        await school.SeedAsync();

        await using var south = await school.OpenAsync(IsolatedSchool.South);
        var pupils = new List<int>();

        await foreach (var pupil in south.IsolatedPupils())
        {
            pupils.Add(pupil.Id);
        }

        await Assert.That(pupils).IsEquivalentTo([101]);

        await using var owner = GoodbPostgres.CreateSessionFactory(
            school.OwnerConnection,
            log.ForPostgreSql()
        );

        await using var unheld = await owner.OpenSessionAsync(
            IsolatedSchool.ValuesOf(IsolatedSchool.South)
        );

        await Assert
            .That(async () => await unheld.IsolatedAddPupil(200, "nobody", 1))
            .Throws<InvalidOperationException>();
    }

    [Test]
    public async Task A_write_that_never_gets_the_lock_still_names_its_parameters()
    {
        await using var database = await SqliteFileDatabase.CreateAsync("Default Timeout=1");
        var log = new RecordedLog();

        await using var dataSource = GoodbSqlite.CreateDataSource(
            database.ConnectionString,
            log.ForSqlite(values: true)
        );

        await using var holder = new SqliteConnection(database.ConnectionString);
        await holder.OpenAsync();
        await using var holding = holder.CreateCommand();
        holding.CommandText = "BEGIN IMMEDIATE";
        await holding.ExecuteNonQueryAsync();
        await using var db = await dataSource.OpenAsync();

        await CaughtAsync(() => db.ExecuteAsync(new AdmittedStatement(Restock(5))).AsTask());

        var entry = log.Entries.Single();
        await Assert.That(entry.Level).IsEqualTo(LogLevel.Error);
        await Assert.That(entry.Parameters).IsEqualTo("@p1=5");
    }

    [Test]
    public async Task A_write_cancelled_before_it_was_bound_still_names_its_parameters()
    {
        await using var scene = await Scene.CreateAsync("sqlite", values: true);
        await using var db = await scene.DataSource.OpenAsync();
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await CaughtAsync(() =>
            db.ExecuteAsync(new AdmittedStatement(Restock(5)), cancellation.Token).AsTask()
        );

        var entry = scene.Log.Entries.Single();
        await Assert.That(entry.Event.Id).IsEqualTo(SqlLogEvents.StatementCancelled);
        await Assert.That(entry.Parameters).IsEqualTo("@p1=5");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_value_cannot_break_the_line_of_an_entry(string provider)
    {
        await using var scene = await Scene.CreateAsync(provider, values: true);
        await using var session = await scene.Factory.OpenSessionAsync();

        await session.CreateWidget(Guid.NewGuid(), "a\r\nb\u0085c\u2028d\u2029e", 1);

        await Assert
            .That(scene.Log.Entries.Single().Parameters)
            .Contains("'a\\r\\nb\\u0085c\\u2028d\\u2029e'");
    }

    private static PreparedStatement Restock(int quantity) =>
        new("UPDATE \"catalog.widget\" SET quantity = @p1", writer => writer.Write(1, quantity));

    private static int ReadInt(IFieldReader reader) => reader.GetValue<int>(0);

    private static async Task<List<int>> ReadAsync(IDbSession db, string sql)
    {
        var read = new List<int>();

        await foreach (
            var row in db.QueryAsync(new AdmittedStatement(new PreparedStatement(sql)), ReadInt)
        )
        {
            read.Add(row);
        }

        return read;
    }

    private static string Positions(string provider, params string[] values)
    {
        var prefix = provider == "postgres" ? "$" : "@p";

        return string.Join(", ", values.Select((x, i) => $"{prefix}{i + 1}={x}"));
    }

    private static async Task<Exception> CaughtAsync(Func<Task> call)
    {
        try
        {
            await call();
        }
        catch (Exception exception)
        {
            return exception;
        }

        throw new InvalidOperationException("The call did not fail.");
    }

    // A store, a factory and a data source that log to the same place.
    private sealed class Scene : IAsyncDisposable
    {
        private readonly ProviderHarness _harness;

        private Scene(
            ProviderHarness harness,
            RecordedLog log,
            IDataSource dataSource,
            ISessionFactory factory
        )
        {
            _harness = harness;
            Log = log;
            DataSource = dataSource;
            Factory = factory;
        }

        public RecordedLog Log { get; }

        public IDataSource DataSource { get; }

        public ISessionFactory Factory { get; }

        public string ConnectionString => _harness.ConnectionString;

        public static async Task<Scene> CreateAsync(
            string provider,
            bool values = false,
            LogLevel level = LogLevel.Debug
        )
        {
            var harness = await ProviderHarness.CreateAsync(provider);
            var log = new RecordedLog(level);

            var dataSource =
                provider == "postgres"
                    ? GoodbPostgres.CreateDataSource(
                        harness.ConnectionString,
                        log.ForPostgreSql(values)
                    )
                    : GoodbSqlite.CreateDataSource(harness.ConnectionString, log.ForSqlite(values));

            return new Scene(harness, log, dataSource, new SessionFactory(dataSource));
        }

        public async ValueTask DisposeAsync()
        {
            await Factory.DisposeAsync();
            await _harness.DisposeAsync();
        }
    }
}
