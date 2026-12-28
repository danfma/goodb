using Goodb.Abstractions.Sessions;
using Goodb.Core.Persistence;
using Goodb.Provider.PostgreSql;
using Goodb.Providers.ConformanceTests.Schema.Parcels;
using Npgsql;

namespace Goodb.Providers.ConformanceTests;

// Features 048 and 065: the table of the items lets the role of a policy of its owner through, and nobody else.
public sealed class CollectionTableRolePolicyConformanceTests
{
    private const string Refusal = "has a policy, and the session holds no";

    // The question of the role for the first table of a statement, which is written once in it.
    private const string Question = "goodb:left:0:";

    private static readonly Guid North = new("11111111-1111-1111-1111-111111111111");

    private static readonly Guid South = new("22222222-2222-2222-2222-222222222222");

    private static async Task<ProviderHarness> SeededAsync()
    {
        var owner = await ProviderHarness.CreateAsync("postgres");
        await SeedAsync(owner);

        return owner;
    }

    private static Task SeedAsync(ProviderHarness owner) =>
        owner.ExecuteAsync(
            $"""
            INSERT INTO parcels.parcel (id, tenant_id) VALUES (1, '{North}'), (101, '{South}');
            INSERT INTO parcels.parcel_labels (parcel_id, value) VALUES (1, 'north'), (101, 'south');
            INSERT INTO parcels.parcel_stops (parcel_id, position, place) VALUES (101, 0, 'harbour');
            """
        );

    // A login role that may use the tables, and that is a member of the role of a policy when one is given.
    private static async Task<(string Name, string Connection)> RoleAsync(
        ProviderHarness owner,
        string? grantedRole = null
    )
    {
        var role = $"par_{Guid.NewGuid():N}";

        await owner.ExecuteAsync(
            $"""
            CREATE ROLE {role} LOGIN PASSWORD 'parcels' NOSUPERUSER NOBYPASSRLS;
            GRANT USAGE ON SCHEMA parcels TO {role};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA parcels TO {role};
            """
        );

        if (grantedRole is not null)
        {
            await owner.ExecuteAsync($"GRANT {grantedRole} TO {role}");
        }

        var connection = new NpgsqlConnectionStringBuilder(owner.ConnectionString)
        {
            Username = role,
            Password = "parcels",
            MaxPoolSize = 2,
            Timeout = 10,
        }.ConnectionString;

        return (role, connection);
    }

    private static SessionFactory FactoryOf(string connection) =>
        new(GoodbPostgres.CreateDataSource(connection, new PostgreSqlOptions()));

    private static async Task<List<string>> LabelsAsync(ISession session)
    {
        var parcels = await session.ParcelsAll().ToListAsync();

        return [.. parcels.SelectMany(x => x.Labels).Order()];
    }

    private static Task<IReadOnlyList<string>> StoredAsync(ProviderHarness owner) =>
        owner.RowsAsync("SELECT parcel_id, value FROM parcels.parcel_labels ORDER BY 1, 2");

    [Test]
    public async Task The_role_of_the_policy_reads_and_writes_the_items_of_every_tenant_without_values()
    {
        await using var owner = await SeededAsync();
        var (_, connection) = await RoleAsync(owner, "outbox_dispatcher");
        await using var factory = FactoryOf(connection);
        await using var session = await factory.OpenSessionAsync();

        await Assert.That(await LabelsAsync(session)).IsEquivalentTo(["north", "south"]);
        await Assert.That(await session.ParcelsLabel(101, "sent")).IsEqualTo(1);
        await session.ParcelsAddOf(2, North, new HashSet<string> { "added" });

        await Assert
            .That(await StoredAsync(owner))
            .IsEquivalentTo(["1 north", "2 added", "101 south", "101 sent"]);
    }

    [Test]
    [Arguments(null)]
    [Arguments("outbox_relay")]
    [Arguments("outbox_auditor")]
    public async Task A_role_without_a_policy_that_needs_no_value_is_refused_before_an_item_is_written(
        string? granted
    )
    {
        await using var owner = await SeededAsync();
        var (_, connection) = await RoleAsync(owner, granted);
        await using var factory = FactoryOf(connection);
        await using var session = await factory.OpenSessionAsync();

        await Assert
            .That(async () => await session.ParcelsLabel(101, "planted"))
            .Throws<InvalidOperationException>()
            .WithMessageContaining(Refusal);

        await Assert
            .That(async () =>
                await session.ParcelsAddOf(2, North, new HashSet<string> { "planted" })
            )
            .Throws<InvalidOperationException>()
            .WithMessageContaining(Refusal);

        await Assert
            .That(async () => await LabelsAsync(session))
            .Throws<InvalidOperationException>()
            .WithMessageContaining(Refusal);

        await Assert.That(await StoredAsync(owner)).IsEquivalentTo(["1 north", "101 south"]);
    }

    [Test]
    [Arguments(null, 1)]
    [Arguments("outbox_dispatcher", 2)]
    [Arguments("outbox_relay", 1)]
    public async Task With_the_values_of_a_tenant_the_items_are_those_that_its_role_reaches(
        string? granted,
        int reached
    )
    {
        await using var owner = await SeededAsync();
        var (_, connection) = await RoleAsync(owner, granted);
        await using var factory = FactoryOf(connection);

        await using var session = await factory.OpenSessionAsync(
            new ParcelsSessionValues { TenantId = North, AuditTenant = North }
        );

        await Assert.That((await LabelsAsync(session)).Count).IsEqualTo(reached);
    }

    // The server of the role writes each statement that it runs, so the questions can be counted.
    [Test]
    public async Task The_role_is_asked_for_once_in_a_statement_that_reads_the_owner_and_its_items()
    {
        // A server of its own, whose log holds what this test runs.
        await using var owner = await ProviderHarness.StartPostgresAsync(
            "postgres:16-alpine",
            async x => await GoodbPostgres.EnsureCreatedAsync(x)
        );

        await SeedAsync(owner);
        var (name, connection) = await RoleAsync(owner, "outbox_dispatcher");
        await owner.ExecuteAsync($"ALTER ROLE {name} SET log_statement = 'all'");
        await using var factory = FactoryOf(connection);
        await using var session = await factory.OpenSessionAsync();

        await Assert.That(await LabelsAsync(session)).IsEquivalentTo(["north", "south"]);

        // Logged after the statement: once it is there, so is all that the statement logged.
        const string end = "the labels are read";
        await owner.ExecuteAsync($"DO $$ BEGIN RAISE LOG '{end}'; END $$");
        var log = await owner.ServerLogWithAsync(end);

        await Assert.That(log.Split(Question).Length - 1).IsEqualTo(1);
    }
}
