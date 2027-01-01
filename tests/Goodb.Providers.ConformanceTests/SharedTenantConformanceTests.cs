using Goodb.Abstractions.Sessions;
using Goodb.Core.Persistence;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.CommonBilling;
using Goodb.Providers.ConformanceTests.Schema.CommonGround;
using Goodb.Providers.ConformanceTests.Schema.CommonOrders;
using Npgsql;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 123: two modules kept apart by the session value of a third, read as a role that does not own the tables, through
/// a pool of one connection that resets nothing.
/// </summary>
public sealed class SharedTenantConformanceTests
{
    private static readonly Guid North = IsolatedSchool.North;

    private static readonly Guid South = IsolatedSchool.South;

    [Test]
    public async Task Each_tenant_sees_its_rows_alone_in_both_modules()
    {
        await using var tenants = await SeededAsync();

        await AssertSeesAsync(tenants, North, 1);
        await AssertSeesAsync(tenants, South, 101);
    }

    [Test]
    public async Task Tenants_that_take_turns_on_one_connection_never_see_each_other()
    {
        await using var tenants = await SeededAsync();

        for (var turn = 0; turn < 5; turn++)
        {
            await AssertSeesAsync(tenants, North, 1);
            await AssertRefusedWithoutValueAsync(tenants.Sessions);
            await AssertSeesAsync(tenants, South, 101);
        }
    }

    [Test]
    public async Task Without_the_value_nothing_is_read_or_written_in_either_module()
    {
        await using var tenants = await SeededAsync();

        await AssertRefusedWithoutValueAsync(tenants.Sessions);

        // The value of the same name of another module is another value.
        await using var session = await tenants.Sessions.OpenSessionAsync(Billing(North));

        foreach (var refusal in await RefusalsOfAsync(session))
        {
            await Assert.That(refusal).Contains("CommonGroundSessionValues");
        }

        await Assert.That(await tenants.TitlesAsync()).IsEqualTo("north,south");
    }

    [Test]
    public async Task A_write_reaches_the_rows_of_the_tenant_alone()
    {
        await using var tenants = await SeededAsync();
        await using var session = await tenants.Sessions.OpenSessionAsync(Common(South));

        await Assert.That(await session.CommonRenameOrders("renamed")).IsEqualTo(1);
        await Assert.That(await tenants.TitlesAsync()).IsEqualTo("north,renamed");
    }

    [Test]
    public async Task Two_values_of_one_name_are_never_mixed()
    {
        await using var tenants = await SeededAsync();

        await using (
            var mixed = await tenants.Sessions.OpenSessionAsync([Common(North), Billing(South)])
        )
        {
            await mixed.CommonAddPayout(7);
            await mixed.CommonAddStatement(7);
            await mixed.CommonAddOpen(7);

            await Assert.That(await IdsAsync(mixed.CommonInvoices(), x => x.Id)).IsEqualTo("1");
            await Assert.That(await IdsAsync(mixed.CommonPayouts(), x => x.Id)).IsEqualTo("7");
            await Assert.That(await IdsAsync(mixed.CommonStatements(), x => x.Id)).IsEqualTo("7");
            await Assert.That(await IdsAsync(mixed.CommonBothValues(), x => x.Id)).IsEqualTo("7");
        }

        await using var swapped = await tenants.Sessions.OpenSessionAsync([
            Common(South),
            Billing(North),
        ]);

        await Assert.That(await IdsAsync(swapped.CommonPayouts(), x => x.Id)).IsEqualTo("");
        await Assert.That(await IdsAsync(swapped.CommonStatements(), x => x.Id)).IsEqualTo("");
        await Assert.That(await IdsAsync(swapped.CommonBothValues(), x => x.Id)).IsEqualTo("");

        await Assert
            .That(
                await tenants.RowsAsync("SELECT tenant_id, account FROM common_billing.statement")
            )
            .IsEqualTo($"{North} {South}");
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task A_table_with_the_policies_of_two_modules_needs_both_values(bool holdsCommon)
    {
        await using var tenants = await SeededAsync();

        await using var session = await tenants.Sessions.OpenSessionAsync(
            holdsCommon ? Common(North) : Billing(North)
        );

        var refusal = await RefusalOf(async () =>
            await IdsAsync(session.CommonStatements(), x => x.Id)
        );

        await Assert
            .That(refusal)
            .Contains(
                holdsCommon
                    ? "holds no CommonBillingSessionValues"
                    : "holds no CommonGroundSessionValues"
            );
    }

    // The policy of the role gives it more rows, by the value of the other module, and nobody else any.
    [Test]
    public async Task A_policy_of_a_role_reads_the_value_of_its_own_module()
    {
        await using var tenants = await SharedTenants.CreateAsync();
        await using var relay = SharedTenants.SessionsOf(await tenants.RoleAsync("outbox_relay"));

        foreach (
            var (common, id, account) in new[]
            {
                (North, 1, North),
                (South, 2, North),
                (South, 3, South),
            }
        )
        {
            await using var writer = await tenants.Sessions.OpenSessionAsync([
                Common(common),
                Billing(common),
            ]);

            await writer.CommonAddNotice(id, account);
        }

        await using var plain = await tenants.Sessions.OpenSessionAsync([
            Common(North),
            Billing(South),
        ]);

        await using var ofRole = await relay.OpenSessionAsync([Common(North), Billing(South)]);

        await Assert.That(await IdsAsync(plain.CommonNotices(), x => x.Id)).IsEqualTo("1");
        await Assert.That(await IdsAsync(ofRole.CommonNotices(), x => x.Id)).IsEqualTo("1,3");
    }

    [Test]
    [Arguments(true, "CommonBillingSessionValues")]
    [Arguments(false, "CommonGroundSessionValues")]
    public async Task A_table_with_a_policy_of_a_role_needs_the_values_of_both_modules(
        bool holdsCommon,
        string missing
    )
    {
        await using var tenants = await SharedTenants.CreateAsync();

        await using var session = await tenants.Sessions.OpenSessionAsync(
            holdsCommon ? Common(North) : Billing(North)
        );

        var read = await RefusalOf(async () => await IdsAsync(session.CommonNotices(), x => x.Id));
        var written = await RefusalOf(async () => await session.CommonAddNotice(1, North));

        await Assert.That(read).Contains($"holds no {missing}");
        await Assert.That(written).Contains($"holds no {missing}");
    }

    [Test]
    public async Task An_abstract_entity_of_another_module_keeps_each_tenant_apart()
    {
        await using var tenants = await SharedTenants.CreateAsync();

        await using (var north = await tenants.Sessions.OpenSessionAsync(Common(North)))
        {
            await north.CommonAddParcel(1, "north");
        }

        await using (var south = await tenants.Sessions.OpenSessionAsync(Common(South)))
        {
            await south.CommonAddParcel(101, "south");

            await Assert.That(await IdsAsync(south.CommonParcels(), x => x.Id)).IsEqualTo("101");
            await Assert.That(await south.CommonDropParcels()).IsEqualTo(1);
        }

        await Assert
            .That(await tenants.RowsAsync("SELECT id, owner FROM common_orders.parcel"))
            .IsEqualTo($"1 {North}");

        await using var without = await tenants.Sessions.OpenSessionAsync(Billing(North));

        var refusals = new[]
        {
            await RefusalOf(async () => await IdsAsync(without.CommonParcels(), x => x.Id)),
            await RefusalOf(async () => await without.CommonAddParcel(9, "planted")),
            await RefusalOf(async () => await without.CommonDropParcels()),
        };

        foreach (var refusal in refusals)
        {
            await Assert.That(refusal).Contains("CommonGroundSessionValues");
        }
    }

    // 048: the table of a collection has no tenant of its own, and is held by the policy of its owner.
    [Test]
    public async Task The_table_of_a_collection_is_held_by_the_value_of_the_other_module()
    {
        await using var tenants = await SeededAsync();

        await using (var north = await tenants.Sessions.OpenSessionAsync(Common(North)))
        {
            await north.CommonAddTagged(2, "tagged", new HashSet<string> { "first" });
            await north.CommonTagOrders("north");
        }

        await using (var south = await tenants.Sessions.OpenSessionAsync(Common(South)))
        {
            await south.CommonTagOrders("south");

            await Assert.That(await TagsAsync(south)).IsEqualTo("101:south");
        }

        await using (var north = await tenants.Sessions.OpenSessionAsync(Common(North)))
        {
            await Assert.That(await TagsAsync(north)).IsEqualTo("1:north 2:first+north");
        }

        await using var without = await tenants.Sessions.OpenSessionAsync(Billing(North));

        var read = await RefusalOf(async () => await TagsAsync(without));
        var written = await RefusalOf(async () => await without.CommonTagOrders("planted"));

        await Assert.That(read).Contains("CommonGroundSessionValues");
        await Assert.That(written).Contains("CommonGroundSessionValues");

        // Whoever asks the table itself, without the code of Goodb, is held too.
        await Assert
            .That(await tenants.CountAsApplicationAsync("common_orders.order_tags", South))
            .IsEqualTo(1);

        await Assert
            .That(await tenants.CountAsApplicationAsync("common_orders.order_tags", tenant: null))
            .IsEqualTo(0);
    }

    [Test]
    public async Task A_transaction_of_the_application_is_held_to_the_value_of_the_other_module()
    {
        await using var tenants = await SeededAsync();
        await using var connection = new NpgsqlConnection(tenants.ApplicationConnection);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();

        await using var session = GoodbPostgres.CreateSession(
            connection,
            transaction,
            Common(North)
        );

        foreach (var refusal in await RefusalsOfAsync(session))
        {
            await Assert.That(refusal).Contains("common_ground.tenant_id");
        }

        await SetAsync(connection, transaction, South);

        foreach (var refusal in await RefusalsOfAsync(session))
        {
            await Assert.That(refusal).Contains("common_ground.tenant_id");
        }

        await SetAsync(connection, transaction, North);
        await AssertSeesAsync(session, 1);

        await using var without = GoodbPostgres.CreateSession(connection, transaction);

        foreach (var refusal in await RefusalsOfAsync(without))
        {
            await Assert.That(refusal).Contains("CommonGroundSessionValues");
        }
    }

    [Test]
    public async Task SQLite_holds_no_policy_and_still_asks_for_the_values()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");

        await using (var session = await harness.Factory.OpenSessionAsync(Common(North)))
        {
            await session.CommonAddOrder(1, "north");
            await session.CommonAddInvoice(1);
        }

        await using (var session = await harness.Factory.OpenSessionAsync(Common(South)))
        {
            await Assert.That(await IdsAsync(session.CommonOrderList(), x => x.Id)).IsEqualTo("1");

            await Assert
                .That(await IdsAsync(session.CommonOrdersOfSession(), x => x.Id))
                .IsEqualTo("");
        }

        await AssertRefusedWithoutValueAsync(harness.Factory);
    }

    private static CommonGroundSessionValues Common(Guid tenant) => new() { TenantId = tenant };

    private static CommonBillingSessionValues Billing(Guid tenant) => new() { TenantId = tenant };

    private static async Task<SharedTenants> SeededAsync()
    {
        var tenants = await SharedTenants.CreateAsync();

        foreach (var (tenant, id, title) in new[] { (North, 1, "north"), (South, 101, "south") })
        {
            await using var session = await tenants.Sessions.OpenSessionAsync(Common(tenant));
            await session.CommonAddOrder(id, title);
            await session.CommonAddInvoice(id);
        }

        return tenants;
    }

    private static async Task AssertSeesAsync(SharedTenants tenants, Guid tenant, int id)
    {
        await using var session = await tenants.Sessions.OpenSessionAsync(Common(tenant));

        await AssertSeesAsync(session, id);
    }

    private static async Task AssertSeesAsync(ISession session, int id)
    {
        var expected = $"{id}";

        await Assert.That(await IdsAsync(session.CommonOrderList(), x => x.Id)).IsEqualTo(expected);

        await Assert
            .That(await IdsAsync(session.CommonOrdersOfSession(), x => x.Id))
            .IsEqualTo(expected);

        await Assert.That(await IdsAsync(session.CommonInvoices(), x => x.Id)).IsEqualTo(expected);
    }

    private static async Task AssertRefusedWithoutValueAsync(ISessionFactory sessions)
    {
        await using var session = await sessions.OpenSessionAsync();

        foreach (var refusal in await RefusalsOfAsync(session))
        {
            await Assert.That(refusal).Contains("CommonGroundSessionValues");
        }
    }

    private static async Task<string[]> RefusalsOfAsync(ISession session) =>
        [
            await RefusalOf(async () => await IdsAsync(session.CommonOrderList(), x => x.Id)),
            await RefusalOf(async () => await IdsAsync(session.CommonOrdersOfSession(), x => x.Id)),
            await RefusalOf(async () => await session.CommonAddOrder(9, "planted")),
            await RefusalOf(async () => await session.CommonRenameOrders("taken")),
            await RefusalOf(async () => await session.GetAsync(new OrderKey(1))),
            await RefusalOf(async () => await IdsAsync(session.CommonInvoices(), x => x.Id)),
            await RefusalOf(async () => await session.CommonAddInvoice(9)),
        ];

    private static async Task<string> RefusalOf(Func<Task> act)
    {
        try
        {
            await act();
        }
        catch (InvalidOperationException refusal)
        {
            return refusal.Message;
        }

        return "nothing was refused";
    }

    private static async Task<string> IdsAsync<T>(IAsyncEnumerable<T> rows, Func<T, int> idOf)
    {
        var ids = new List<int>();

        await foreach (var row in rows)
        {
            ids.Add(idOf(row));
        }

        return string.Join(",", ids);
    }

    private static async Task<string> TagsAsync(ISession session)
    {
        var orders = new List<string>();

        await foreach (var order in session.CommonOrderTags())
        {
            orders.Add($"{order.Id}:{string.Join("+", order.Tags.Order(StringComparer.Ordinal))}");
        }

        return string.Join(" ", orders);
    }

    private static async Task SetAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid tenant
    )
    {
        await using var command = new NpgsqlCommand(
            "SELECT set_config('common_ground.tenant_id', $1, true)",
            connection,
            transaction
        );

        command.Parameters.Add(new NpgsqlParameter { Value = tenant.ToString() });
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>The tables of the two modules, and the role that the policies hold.</summary>
    private sealed class SharedTenants : IAsyncDisposable
    {
        private readonly ProviderHarness _owner;

        private SharedTenants(ProviderHarness owner, string applicationConnection)
        {
            _owner = owner;
            ApplicationConnection = applicationConnection;

            Sessions = SessionsOf(applicationConnection);
        }

        public string ApplicationConnection { get; }

        public ISessionFactory Sessions { get; }

        public static async Task<SharedTenants> CreateAsync()
        {
            var owner = await ProviderHarness.CreateAsync("postgres");
            return new SharedTenants(owner, await RoleOfAsync(owner, grantedRole: null));
        }

        /// <summary>The connection of a new role that has what the other one has.</summary>
        public Task<string> RoleAsync(string grantedRole) => RoleOfAsync(_owner, grantedRole);

        public static SessionFactory SessionsOf(string connection) =>
            new SessionFactory(GoodbPostgres.CreateDataSource(connection, new PostgreSqlOptions()));

        public async Task<long> CountAsApplicationAsync(string table, Guid? tenant)
        {
            await using var connection = new NpgsqlConnection(ApplicationConnection);
            await connection.OpenAsync();
            await using var transaction = await connection.BeginTransactionAsync();

            if (tenant is { } value)
            {
                await SetAsync(connection, transaction, value);
            }

            await using var command = new NpgsqlCommand(
                $"SELECT count(*) FROM {table}",
                connection,
                transaction
            );

            return (long)(await command.ExecuteScalarAsync())!;
        }

        public Task<string> TitlesAsync() =>
            RowsAsync("SELECT title FROM common_orders.\"order\" ORDER BY id");

        public async Task<string> RowsAsync(string sql) =>
            string.Join(",", await _owner.RowsAsync(sql));

        public async ValueTask DisposeAsync()
        {
            await Sessions.DisposeAsync();
            await _owner.DisposeAsync();
        }

        private static async Task<string> RoleOfAsync(ProviderHarness owner, string? grantedRole)
        {
            var role = $"shared_{Guid.NewGuid():N}";

            await owner.ExecuteAsync(
                $"""
                CREATE ROLE {role} LOGIN PASSWORD 'isolated' NOSUPERUSER NOBYPASSRLS;
                GRANT USAGE ON SCHEMA common_orders, common_billing TO {role};
                GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA common_orders, common_billing TO {role};
                """
            );

            if (grantedRole is not null)
            {
                await owner.ExecuteAsync($"GRANT {grantedRole} TO {role} WITH INHERIT TRUE");
            }

            var connection = new NpgsqlConnectionStringBuilder(owner.ConnectionString)
            {
                Username = role,
                Password = "isolated",
                MaxPoolSize = 1,
                NoResetOnClose = true,
                Timeout = 10,
            };

            return connection.ConnectionString;
        }
    }
}
