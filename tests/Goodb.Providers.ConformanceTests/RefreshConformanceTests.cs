using Goodb.Abstractions.Sessions;
using Goodb.Core.Migrations;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.Takings;
using Npgsql;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// <c>refresh</c> of a materialized view (099): PostgreSQL shows the former rows until it, and SQLite always the present
/// ones.
/// </summary>
public sealed class RefreshConformanceTests
{
    [Test]
    [Arguments("postgres", false, "")]
    [Arguments("postgres", true, "")]
    [Arguments("sqlite", false, "1:20")]
    [Arguments("sqlite", true, "1:20")]
    public async Task Rows_are_the_former_ones_until_it_on_PostgreSQL_alone(
        string provider,
        bool isBesideReaders,
        string before
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.TakingsAdd(1, shop: 1, amount: 20);

        var former = await ShownAsync(session);

        if (isBesideReaders)
        {
            await session.TakingsRefreshBesideReaders();
        }
        else
        {
            await session.TakingsRefresh();
        }

        await Assert.That(former).IsEqualTo(before);
        await Assert.That(await ShownAsync(session)).IsEqualTo("1:20");

        await Assert
            .That((await session.TakingsGoodShops()).Select(x => x.Shop))
            .IsEquivalentTo([1]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task After_other_commands_it_sees_their_rows_and_leaves_their_result(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var added = await session.TakingsAddAndRefresh(1, shop: 1, amount: 5);
        var one = await ShownAsync(session);
        var ids = await session.TakingsAddAll([new(2, 1, 6), new(3, 2, 7)]);
        var three = await ShownAsync(session);
        var raised = await session.TakingsRaiseAndRefresh(shop: 1, amount: 30);
        var none = await session.TakingsRaiseAndRefresh(shop: 9, amount: 30);

        await Assert.That(added).IsEqualTo(1);
        await Assert.That(one).IsEqualTo("1:5");
        await Assert.That(ids).IsEquivalentTo([2, 3]);
        await Assert.That(three).IsEqualTo("1:11 2:7");
        await Assert.That(raised).IsEqualTo(2);
        await Assert.That(none).IsEqualTo(0);
        await Assert.That(await ShownAsync(session)).IsEqualTo("1:60 2:7");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task What_is_rolled_back_brings_the_former_rows_back(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.TakingsAddAndRefresh(1, shop: 1, amount: 5);

        await using (var transaction = await session.BeginTransactionAsync())
        {
            await session.TakingsAddAndRefresh(2, shop: 1, amount: 6);

            await Assert.That(await ShownAsync(session)).IsEqualTo("1:11");
            await transaction.RollbackAsync();
        }

        var afterRollback = await ShownAsync(session);

        await Assert
            .That(async () => await session.TakingsRefreshAndAdd(3, other: 1, shop: 4, amount: 9))
            .ThrowsException();

        await Assert.That(afterRollback).IsEqualTo("1:5");
        await Assert.That(await ShownAsync(session)).IsEqualTo("1:5");
    }

    // It would go on showing the rows of every tenant, so a program that makes its schema does not start with it (ORM699).
    [Test]
    public async Task A_schema_that_is_there_is_refused_where_a_table_under_it_got_row_security()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var dataSource = GoodbPostgres.CreateDataSource(harness.ConnectionString);
        await using var session = await dataSource.OpenAsync();
        await SchemaInitializer.EnsureCreatedAsync(session);
        await harness.ExecuteAsync("ALTER TABLE takings.taking ENABLE ROW LEVEL SECURITY");

        await Assert
            .That(async () => await SchemaInitializer.EnsureCreatedAsync(session))
            .Throws<PostgresException>()
            .WithMessageContaining(
                "ORM699: 'ShopTaking' is materialized and reads \"takings\".\"taking\""
            );
    }

    // To remove '@materialized' leaves the one that is there, whose name the plain view needs. What the message says to run
    // makes room for it, with the views that read it: one of the project, and one of somebody else.
    [Test]
    public async Task What_it_says_to_run_drops_the_view_that_is_there()
    {
        const string views =
            "SELECT relname FROM pg_class WHERE relname IN ('shop_taking', 'good_shop', 'Of \"others\"') ORDER BY 1";

        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var dataSource = GoodbPostgres.CreateDataSource(harness.ConnectionString);
        await using var session = await dataSource.OpenAsync();
        await SchemaInitializer.EnsureCreatedAsync(session);

        await harness.ExecuteAsync(
            "CREATE MATERIALIZED VIEW takings.\"Of \"\"others\"\"\" AS SELECT g.shop, s.total FROM takings.good_shop g JOIN takings.shop_taking s ON s.shop = g.shop; "
                + "ALTER TABLE takings.taking ENABLE ROW LEVEL SECURITY"
        );

        var before = await harness.RowsAsync(views);

        var refused = await Assert
            .That(async () => await SchemaInitializer.EnsureCreatedAsync(session))
            .Throws<PostgresException>();

        var said = refused!.MessageText;
        await harness.ExecuteAsync(said[said.IndexOf("DROP ", StringComparison.Ordinal)..]);

        await Assert.That(before.Count).IsEqualTo(3);
        await Assert.That(await harness.RowsAsync(views)).IsEmpty();

        await harness.ExecuteAsync(
            "CREATE VIEW takings.shop_taking WITH (security_invoker = true) AS SELECT shop, amount AS total FROM takings.taking"
        );

        await Assert.That(await harness.RowsAsync(views)).IsEquivalentTo(["shop_taking"]);
    }

    // PostgreSQL takes two views that read each other, and a rule of a table that reads a view: the question ends, and the table
    // is no view to drop.
    [Test]
    public async Task Views_that_read_each_other_and_the_rule_of_a_table_do_not_stop_the_refusal()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var dataSource = GoodbPostgres.CreateDataSource(harness.ConnectionString);
        await using var session = await dataSource.OpenAsync();
        await SchemaInitializer.EnsureCreatedAsync(session);

        await harness.ExecuteAsync(
            "CREATE VIEW takings.one AS SELECT shop FROM takings.shop_taking; "
                + "CREATE VIEW takings.other AS SELECT shop FROM takings.one; "
                + "CREATE OR REPLACE VIEW takings.one AS SELECT o.shop FROM takings.other o JOIN takings.shop_taking s ON s.shop = o.shop; "
                + "CREATE TABLE takings.ruled (shop int); "
                + "CREATE RULE seen AS ON INSERT TO takings.ruled DO ALSO SELECT shop FROM takings.shop_taking; "
                + "ALTER TABLE takings.taking ENABLE ROW LEVEL SECURITY"
        );

        using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        var refused = await Assert
            .That(async () => await SchemaInitializer.EnsureCreatedAsync(session, patience.Token))
            .Throws<PostgresException>();

        await Assert.That(refused!.MessageText).Contains("DROP VIEW takings.other;");
        await Assert.That(refused.MessageText).DoesNotContain("takings.ruled");
    }

    [Test]
    public async Task It_is_logged_as_a_statement_where_it_is_sent()
    {
        using var log = new RecordedLog();
        await using var harness = await ProviderHarness.CreateAsync("postgres");

        await using var factory = GoodbPostgres.CreateSessionFactory(
            harness.ConnectionString,
            log.ForPostgreSql()
        );

        await using var session = await factory.OpenSessionAsync();
        await session.TakingsAddAndRefresh(1, shop: 1, amount: 5);
        await session.TakingsRefreshBesideReaders();

        var sent = log
            .Entries.Where(x => x.Properties.ContainsKey("Sql") && x.Sql.Contains("REFRESH"))
            .ToList();

        await Assert
            .That(sent.Select(x => x.Sql))
            .IsEquivalentTo([
                "REFRESH MATERIALIZED VIEW \"takings\".\"shop_taking\"",
                "REFRESH MATERIALIZED VIEW CONCURRENTLY \"takings\".\"shop_taking\"",
            ]);

        await Assert.That(string.Join(' ', sent.Select(x => x.Rows))).IsEqualTo("0 0");
    }

    [Test]
    public async Task SQLite_is_sent_nothing()
    {
        using var log = new RecordedLog();
        await using var harness = await ProviderHarness.CreateAsync("sqlite");

        await using var factory = GoodbSqlite.CreateSessionFactory(
            harness.ConnectionString,
            log.ForSqlite()
        );

        await using var session = await factory.OpenSessionAsync();
        log.Clear();
        await session.TakingsRefresh();
        await session.TakingsRefreshBesideReaders();

        await Assert.That(log.Entries).IsEmpty();

        await session.TakingsAddAndRefresh(1, shop: 1, amount: 5);

        await Assert.That(log.Entries.Count(x => x.Properties.ContainsKey("Sql"))).IsEqualTo(1);
    }

    // Who reads stops at the first, until the transaction ends, and not at the second.
    [Test]
    public async Task Readers_wait_for_it_unless_it_is_concurrently()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var writer = await harness.Factory.OpenSessionAsync();
        await writer.TakingsAddAndRefresh(1, shop: 1, amount: 5);

        const string read =
            "SET lock_timeout = '300ms'; SELECT shop, total FROM takings.shop_taking";

        await using (await writer.BeginTransactionAsync())
        {
            await writer.TakingsRefreshBesideReaders();

            await Assert.That(await harness.RowsAsync(read)).IsEquivalentTo(["1 5"]);
        }

        await using (await writer.BeginTransactionAsync())
        {
            await writer.TakingsRefresh();

            var refused = await Assert
                .That(async () => await harness.RowsAsync(read))
                .Throws<PostgresException>();

            await Assert.That(refused!.SqlState).IsEqualTo(PostgresErrorCodes.LockNotAvailable);
        }
    }

    // Only the owner may on 16, and from 17 on who was given the privilege.
    [Test]
    [Arguments("postgres:16-alpine", false)]
    [Arguments("postgres:17-alpine", false)]
    [Arguments("postgres:17-alpine", true)]
    public async Task Another_role_needs_the_privilege_of_PostgreSQL_17(string image, bool isGiven)
    {
        await using var harness = await ProviderHarness.StartPostgresAsync(
            image,
            async x => await GoodbPostgres.EnsureCreatedAsync(x)
        );

        await harness.ExecuteAsync(
            "CREATE ROLE app LOGIN PASSWORD 'secret'; GRANT USAGE ON SCHEMA takings TO app; GRANT SELECT ON takings.shop_taking TO app;"
                + (isGiven ? "GRANT MAINTAIN ON takings.shop_taking TO app" : "")
        );

        var asApp = new NpgsqlConnectionStringBuilder(harness.ConnectionString)
        {
            Username = "app",
            Password = "secret",
        };

        await using var factory = GoodbPostgres.CreateSessionFactory(asApp.ConnectionString);
        await using var session = await factory.OpenSessionAsync();

        if (isGiven)
        {
            await session.TakingsRefresh();
            await session.TakingsRefreshBesideReaders();

            return;
        }

        var refused = await Assert
            .That(async () => await session.TakingsRefresh())
            .Throws<PostgresException>();

        await Assert.That(refused!.SqlState).IsEqualTo(PostgresErrorCodes.InsufficientPrivilege);
    }

    // What EnsureCreatedAsync made: the rows, the key and the index.
    [Test]
    public async Task Its_key_is_an_index_of_PostgreSQL()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");

        await Assert
            .That(
                await harness.RowsAsync(
                    "SELECT indexname FROM pg_indexes WHERE tablename = 'shop_taking' ORDER BY 1"
                )
            )
            .IsEquivalentTo(["shop_taking_pkey", "shop_taking_total_idx"]);
    }

    private static async Task<string> ShownAsync(ISession session) =>
        string.Join(' ', (await session.TakingsByShop()).Select(x => $"{x.Shop}:{x.Total}"));
}
