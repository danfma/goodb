using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.Isolation;
using Goodb.Providers.ConformanceTests.Schema.Store;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

public sealed record OrderBuyerDto(string Name);

public sealed record OrderSummaryDto(int Id, decimal Total, OrderBuyerDto Customer);

public sealed record OrdersPageDto(IReadOnlyList<OrderSummaryDto> Items, int Total);

/// <summary>
/// Queries without <c>from</c> returning several results or one value in a single round trip (056),
/// verified on PostgreSQL and SQLite.
/// </summary>
public sealed class SeveralResultsConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_page_with_aggregates_returns_one_row_and_handles_empty_matches(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        // Ada (1) has 4 orders: id 5 (2026-04-01, 0.10), id 3 (2026-03-01, 0.30),
        // id 2 (2026-02-01, 20.20), id 1 (2026-01-01, 10.10). Total = 30.70.
        var first = await session.OrdersPage(1, offset: 0);
        var second = await session.OrdersPage(1, offset: 2);

        await Assert
            .That(first.Items.Select(x => x.Id))
            .IsEquivalentTo([5, 3], CollectionOrdering.Matching);
        await Assert
            .That(second.Items.Select(x => x.Id))
            .IsEquivalentTo([2, 1], CollectionOrdering.Matching);
        await Assert.That(first.Total).IsEqualTo(4);
        await Assert.That(first.HasLarge).IsTrue();
        await Assert.That(first.AllPositive).IsTrue();
        await Assert.That(first.SumTotal).IsEqualTo(30.70m);
        await Assert.That(first.AvgTotal).IsEqualTo(7.675m);
        await Assert.That(first.MinTotal).IsEqualTo(0.10m);
        await Assert.That(first.MaxTotal).IsEqualTo(20.20m);

        // Cyd (3) has no orders: aggregates follow 026 empty-row rules.
        var empty = await session.OrdersPage(3, offset: 0);

        await Assert.That(empty.Items).IsEmpty();
        await Assert.That(empty.Total).IsEqualTo(0);
        await Assert.That(empty.HasLarge).IsFalse();
        await Assert.That(empty.AllPositive).IsTrue();
        await Assert.That(empty.SumTotal).IsEqualTo(0m);
        await Assert.That(empty.AvgTotal).IsNull();
        await Assert.That(empty.MinTotal).IsNull();
        await Assert.That(empty.MaxTotal).IsNull();

        // Negative skip throws before hitting the database.
        await Assert
            .That(async () => await session.OrdersPage(1, offset: -1))
            .Throws<ArgumentOutOfRangeException>();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Single_value_queries_without_from_return_the_value_directly(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        await Assert.That(await session.OrderCount(1)).IsEqualTo(4);
        await Assert.That(await session.OrderCount(3)).IsEqualTo(0);
        await Assert.That(await session.HasAnyOrder(1)).IsTrue();
        await Assert.That(await session.HasAnyOrder(3)).IsFalse();
        await Assert.That(await session.MaxOrderTotal(1)).IsEqualTo(20.20m);
        await Assert.That(await session.MaxOrderTotal(3)).IsNull();
        await Assert
            .That(await session.CustomerOrderIds(1))
            .IsEquivalentTo([1, 2, 3, 5], CollectionOrdering.Matching);
        await Assert.That(await session.CustomerOrderIds(3)).IsEmpty();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Into_let_optional_filters_params_and_groups_work_on_both_databases(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        // Root and nested 'into'.
        var dto = await session.OrdersPageInto(1, offset: 1);

        await Assert.That(dto).IsTypeOf<OrdersPageDto>();
        await Assert.That(dto.Total).IsEqualTo(4);
        await Assert
            .That(dto.Items.Select(x => x.Id))
            .IsEquivalentTo([2, 3], CollectionOrdering.Matching);
        await Assert.That(dto.Items[0].Customer.Name).IsEqualTo("ada");

        // 'let' before 'select': collection reused and scalar computed once.
        var summary = await session.OrdersSummaryWithLet(1, min_qty: 2);
        await Assert.That(summary.Total).IsEqualTo(3);
        await Assert.That(summary.Doubled).IsEqualTo(6);
        await Assert.That(summary.HasLarge).IsTrue();

        // Optional filters: omitted, partial, and all present.
        var all = await session.OrdersSearch(1, size: 10);
        var byCode = await session.OrdersSearch(1, size: 10, code: "A");
        var narrowed = await session.OrdersSearch(1, size: 1, code: "A", min_total: 5m, offset: 0);
        var skipped = await session.OrdersSearch(1, size: 1, code: "A", offset: 1);

        await Assert.That(all.Total).IsEqualTo(4);
        await Assert
            .That(all.Items.Select(x => x.Id))
            .IsEquivalentTo([1, 2, 3, 5], CollectionOrdering.Matching);
        await Assert.That(byCode.Total).IsEqualTo(2);
        await Assert
            .That(byCode.Items.Select(x => x.Id))
            .IsEquivalentTo([1, 3], CollectionOrdering.Matching);
        await Assert.That(narrowed.Total).IsEqualTo(1);
        await Assert.That(narrowed.Items.Select(x => x.Id)).IsEquivalentTo(Ids(1));
        await Assert.That(skipped.Total).IsEqualTo(2);
        await Assert.That(skipped.Items.Select(x => x.Id)).IsEquivalentTo(Ids(3));

        // Plain collection with optional filter (no order by/limit/offset).
        var plainAll = await session.OrdersPlainOptional();
        var plainA = await session.OrdersPlainOptional(code: "A");

        await Assert.That(plainAll.Total).IsEqualTo(5);
        await Assert.That(plainAll.Ids.Count).IsEqualTo(5);
        await Assert.That(plainA.Total).IsEqualTo(2);
        await Assert.That(plainA.Ids.OrderBy(x => x)).IsEquivalentTo([1, 3]);

        // Parameters (required and nullable) and std::now() mixed with subqueries.
        var withNote = await session.OrdersWithParamsAndClock("batch", "present", count_floor: 3);
        var withoutNote = await session.OrdersWithParamsAndClock("batch", null, count_floor: 3);

        await Assert.That(withNote.Label).IsEqualTo("batch");
        await Assert.That(withNote.Note).IsEqualTo("present");
        await Assert.That(withNote.Now.Kind).IsEqualTo(DateTimeKind.Utc);
        await Assert.That(withNote.AboveFloor).IsEqualTo(3);
        await Assert.That(withoutNote.Note).IsNull();

        // Grouped rowless queries (fixed and conditional).
        var groupedFixed = await session.StorePages.FixedSummary(1);
        var groupedFiltered = await session.StorePages.FilteredSummary(1, code: "B");

        await Assert.That(groupedFixed.Total).IsEqualTo(4);
        await Assert
            .That(groupedFixed.Ids)
            .IsEquivalentTo([1, 2, 3, 5], CollectionOrdering.Matching);
        await Assert.That(groupedFiltered.Total).IsEqualTo(1);
        await Assert.That(groupedFiltered.Ids).IsEquivalentTo(Ids(2));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Several_results_run_as_one_statement_and_one_round_trip(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        var log = new RecordedLog();

        await using var loggedFactory = LoggedFactory(provider, harness.ConnectionString, log);

        await using var session = await loggedFactory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        log.Clear();
        var page = await session.OrdersPage(1, offset: 0);

        await Assert.That(page.Total).IsEqualTo(4);

        var statements = log
            .Entries.Where(x =>
                x.Event.Id == Goodb.Core.Persistence.Logging.SqlLogEvents.StatementExecuted
            )
            .ToList();

        await Assert.That(statements.Count).IsEqualTo(1);
        await Assert.That(statements[0].Rows).IsEqualTo(1);
    }

    [Test]
    public async Task All_values_of_one_rowless_query_read_one_snapshot_on_PostgreSQL()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");

        await harness.ExecuteAsync(CreateWaitGate);

        await using (var setup = await harness.Factory.OpenSessionAsync())
        {
            await StoreSeed.SeedAsync(setup);
        }

        const int gate = 56001;

        await using var writerConnection = new NpgsqlConnection(harness.ConnectionString);
        await writerConnection.OpenAsync();

        // Hold an exclusive advisory lock so the query pauses after starting its statement snapshot.
        await ExecuteAsync(writerConnection, $"SELECT pg_advisory_lock({gate})");

        await using var readerSession = await harness.Factory.OpenSessionAsync();
        var queryTask = readerSession.SnapshotOrders(gate).AsTask();

        // Wait deterministically until the query statement is blocked on our advisory lock.
        await Assert.That(await IsWaitingAsync(writerConnection, gate)).IsTrue();

        // Commit a new order while the single statement is mid-execution, then release the gate.
        await using (var writerSession = await harness.Factory.OpenSessionAsync())
        {
            await writerSession.AddOrder(99, 1, 50m, 1, new DateOnly(2026, 5, 1), "NEW");
        }

        await ExecuteAsync(writerConnection, $"SELECT pg_advisory_unlock({gate})");

        var snapshot = await queryTask;

        // Every value in the statement — before, after, and items — saw the same 5-row snapshot.
        await Assert.That(snapshot.Before).IsEqualTo(5);
        await Assert.That(snapshot.Waited).IsEqualTo(1);
        await Assert.That(snapshot.After).IsEqualTo(5);
        await Assert.That(snapshot.Items.Count).IsEqualTo(5);

        // A subsequent call sees the committed 6th order.
        await Assert.That(await readerSession.OrderCount(1)).IsEqualTo(5);
    }

    [Test]
    public async Task Policed_tables_and_session_values_are_enforced_in_rowless_queries()
    {
        await using var school = await IsolatedSchool.CreateAsync();
        await school.SeedAsync();

        await using (var north = await school.OpenAsync(IsolatedSchool.North))
        {
            var page = await north.IsolatedPupilsPage(offset: 0, size: 10);

            await Assert.That(page.Tenant).IsEqualTo(IsolatedSchool.North);
            await Assert.That(page.Total).IsEqualTo(1);
            await Assert.That(page.Items.Select(x => x.Id)).IsEquivalentTo(Ids(1));
        }

        await using (var south = await school.OpenAsync(IsolatedSchool.South))
        {
            var page = await south.IsolatedPupilsPage(offset: 0, size: 10);

            await Assert.That(page.Tenant).IsEqualTo(IsolatedSchool.South);
            await Assert.That(page.Total).IsEqualTo(1);
            await Assert.That(page.Items.Select(x => x.Id)).IsEquivalentTo(Ids(101));
        }

        await using (var withoutValues = await school.Sessions.OpenSessionAsync())
        {
            await Assert
                .That(async () => await withoutValues.IsolatedPupilsPage(offset: 0, size: 10))
                .Throws<InvalidOperationException>();
        }
    }

    [Test]
    public async Task The_values_of_the_application_hold_for_every_table_of_the_statement()
    {
        await using var school = await IsolatedSchool.CreateAsync();
        await school.SeedAsync();

        await using var application = await TenantApplication.BeginAsync(
            school.ApplicationConnection
        );

        await using var session = application.Session(IsolatedSchool.North);

        await Assert
            .That(async () => await session.IsolatedPupilsPage(offset: 0, size: 10))
            .Throws<InvalidOperationException>()
            .WithMessageContaining("is missing");

        await application.SetAsync(TenantApplication.Clearance, "1");
        await application.SetAsync(TenantApplication.Tenant, IsolatedSchool.North.ToString());

        var page = await session.IsolatedPupilsPage(offset: 0, size: 10);

        await Assert.That(page.Items.Select(x => x.Id)).IsEquivalentTo(Ids(1));
        await Assert.That(page.Total).IsEqualTo(1);
    }

    [Test]
    public async Task The_table_of_a_collection_is_held_to_the_tenant_as_well()
    {
        await using var school = await IsolatedSchool.CreateAsync();

        await using (var north = await school.OpenAsync(IsolatedSchool.North))
        {
            await north.IsolatedAddFolder(1, new HashSet<string> { "red" }, []);
        }

        await using var south = await school.OpenAsync(IsolatedSchool.South);
        await south.IsolatedAddFolder(2, new HashSet<string> { "red" }, []);

        await Assert.That(await south.IsolatedFolderCount("red")).IsEqualTo(1);
        await Assert.That(await south.IsolatedFolderCount("blue")).IsEqualTo(0);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_page_that_may_be_left_out_goes_with_the_condition_around_it(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        // The totals after the least are 0.30, 10.10, 20.20 and 100.
        await Assert.That(await session.OrdersOverRanked()).IsEqualTo(5);
        await Assert.That(await session.OrdersOverRanked(size: 2)).IsEqualTo(5);
        await Assert.That(await session.OrdersOverRanked(code: "A")).IsEqualTo(2);
        await Assert.That(await session.OrdersOverRanked(size: 2, code: "A")).IsEqualTo(2);
        await Assert.That(await session.OrdersOverRanked(min_qty: 1)).IsEqualTo(1);
        await Assert.That(await session.OrdersOverRanked(min_qty: 1, size: 2)).IsEqualTo(3);
        await Assert.That(await session.OrdersOverRanked(1, 2, "A")).IsEqualTo(1);
    }

    [Test]
    public async Task A_function_that_gives_no_row_or_several_is_refused()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");

        await harness.ExecuteAsync(
            "CREATE FUNCTION public.goodb_several(count integer) RETURNS SETOF integer "
                + "LANGUAGE sql AS 'SELECT generate_series(1, count)'"
        );

        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert.That(await session.SeveralRows(1)).IsEqualTo(1);

        await Assert
            .That(async () => await session.SeveralRows(2))
            .Throws<InvalidOperationException>()
            .WithMessageContaining("gave several");

        await Assert
            .That(async () => await session.SeveralRows(0))
            .Throws<InvalidOperationException>()
            .WithMessageContaining("gave none");

        await Assert.That(await session.SeveralRows(1)).IsEqualTo(1);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_value_that_cannot_be_read_leaves_the_session_and_its_transaction_usable(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);

        if (provider == "postgres")
        {
            await harness.ExecuteAsync(
                "CREATE FUNCTION public.goodb_absent(value integer) RETURNS integer "
                    + "LANGUAGE sql AS 'SELECT NULL::integer'"
            );
        }

        await using var registering = GoodbSqlite.CreateSessionFactory(
            provider == "sqlite" ? harness.ConnectionString : "Data Source=:memory:",
            new SqliteOptions
            {
                ConfigureConnection = x => x.CreateFunction("goodb_absent", (int _) => (int?)null),
            }
        );

        var factory = provider == "sqlite" ? registering : harness.Factory;
        await using var session = await factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        // As with any call that failed, the transaction still reads, and is only rolled back.
        await using (await session.BeginTransactionAsync())
        {
            await session.AddOrder(6, 3, 1m, 1, new DateOnly(2026, 5, 1), "N");
            await Assert.That(async () => await session.UnreadableBesideCount()).ThrowsException();
            await Assert.That(await session.OrderCount(3)).IsEqualTo(1);
        }

        await Assert.That(await session.OrderCount(3)).IsEqualTo(0);
        await Assert.That(async () => await session.UnreadableBesideCount()).ThrowsException();
        await Assert.That(await session.OrderCount(1)).IsEqualTo(4);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_call_that_was_cancelled_before_it_ran_leaves_the_session_usable(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert
            .That(async () => await session.OrderCount(1, cancelled.Token))
            .Throws<OperationCanceledException>();

        await Assert.That(await session.OrderCount(1)).IsEqualTo(4);
    }

    [Test]
    public async Task A_read_that_is_cancelled_while_it_runs_leaves_the_connection_usable()
    {
        const int gate = 56002;
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await harness.ExecuteAsync(CreateWaitGate);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        await using var holder = new NpgsqlConnection(harness.ConnectionString);
        await holder.OpenAsync();
        await ExecuteAsync(holder, $"SELECT pg_advisory_lock({gate})");

        using var cancellation = new CancellationTokenSource();
        var reading = session.SnapshotOrders(gate, cancellation.Token).AsTask();
        await Assert.That(await IsWaitingAsync(holder, gate)).IsTrue();
        await cancellation.CancelAsync();

        await Assert.That(async () => await reading).Throws<OperationCanceledException>();
        await Assert.That(await session.OrderCount(1)).IsEqualTo(4);
    }

    private const string CreateWaitGate = """
        CREATE FUNCTION public.goodb_wait_gate(gate integer) RETURNS integer LANGUAGE plpgsql AS $$
        BEGIN
            PERFORM pg_advisory_lock_shared(gate);
            PERFORM pg_advisory_unlock_shared(gate);
            RETURN 1;
        END;
        $$
        """;

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    // Whether a statement came to wait for the advisory lock that 'holder' has.
    private static async Task<bool> IsWaitingAsync(NpgsqlConnection holder, int gate)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);

        while (DateTime.UtcNow < deadline)
        {
            await using var probe = new NpgsqlCommand(
                $"SELECT EXISTS (SELECT 1 FROM pg_locks WHERE locktype = 'advisory' AND objid = {gate} AND NOT granted)",
                holder
            );

            if (await probe.ExecuteScalarAsync() is true)
            {
                return true;
            }

            await Task.Delay(25);
        }

        return false;
    }

    private static int[] Ids(params int[] values) => values;

    private static ISessionFactory LoggedFactory(
        string provider,
        string connectionString,
        RecordedLog log
    ) =>
        provider == "postgres"
            ? GoodbPostgres.CreateSessionFactory(connectionString, log.ForPostgreSql())
            : GoodbSqlite.CreateSessionFactory(connectionString, log.ForSqlite());
}
