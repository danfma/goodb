using Goodb.Abstractions.Sessions;
using Goodb.Core.Persistence;
using Goodb.Provider.PostgreSql;
using Goodb.Providers.ConformanceTests.Schema.PruningWards;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// What <c>any</c> and <c>all</c> of a write (104) read is held by the policies of its table, for the owner of a forced
/// one too, and by the tenant that the unit names.
/// </summary>
public sealed class MutationExistencePolicyConformanceTests
{
    private static readonly Guid North = new("11111111-1111-1111-1111-111111111111");

    private static readonly Guid South = new("22222222-2222-2222-2222-222222222222");

    // Wards 1 and 2 are of the north and 3 of the south. The entry in 2 is of the north; those that name 1 and 3 are of
    // the other tenant than the ward.
    private static readonly string Seed = $"""
        INSERT INTO "pruning_wards"."ward" (id, tenant_id, status) VALUES
          (1, '{North}', 'New'), (2, '{North}', 'New'), (3, '{South}', 'New');
        INSERT INTO "pruning_wards"."ward_entry" (id, tenant_id, ward, done) VALUES
          (1, '{South}', 1, false), (2, '{North}', 2, false), (3, '{North}', 3, false);
        """;

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task An_update_neither_reads_nor_writes_rows_of_another_tenant(bool isOwner)
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var factory = await HeldAsync(harness, isOwner);

        await using (var north = await OpenAsync(factory, North))
        {
            await Assert.That(await north.CloseEmptyWards()).IsEqualTo(1);
        }

        await Assert.That(await LeftAsync(harness)).IsEqualTo("1 Closed, 2 New, 3 New");

        await using (var south = await OpenAsync(factory, South))
        {
            await Assert.That(await south.CloseDoneWards()).IsEqualTo(1);
        }

        await Assert.That(await LeftAsync(harness)).IsEqualTo("1 Closed, 2 New, 3 Closed");
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task A_delete_neither_reads_nor_writes_rows_of_another_tenant(bool isOwner)
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var factory = await HeldAsync(harness, isOwner);
        await using var north = await OpenAsync(factory, North);

        await Assert.That(await north.DeleteEmptyWards()).IsEqualTo(1);
        await Assert.That(await LeftAsync(harness)).IsEqualTo("2 New, 3 New");
    }

    // The entry that names ward 1 is of the other tenant (112).
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task A_value_is_read_of_the_rows_of_the_tenant(bool isOwner)
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var factory = await HeldAsync(harness, isOwner);
        await using var north = await OpenAsync(factory, North);

        await Assert.That(await north.CountWardEntries()).IsEqualTo(2);
        await Assert.That(await LeftAsync(harness)).IsEqualTo("1 None, 2 Some, 3 New");
    }

    [Test]
    public async Task A_role_that_no_policy_holds_is_refused_before_anything_is_written()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await harness.ExecuteAsync(Seed);
        await using var session = await OpenAsync(harness.Factory, North);

        await Assert
            .That(async () => await session.DeleteEmptyWards())
            .Throws<InvalidOperationException>();

        await Assert.That(await LeftAsync(harness)).IsEqualTo("1 New, 2 New, 3 New");
    }

    [Test]
    public async Task A_role_that_no_policy_holds_is_refused_for_what_a_value_alone_reads()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await harness.ExecuteAsync(Seed);

        await harness.ExecuteAsync(
            "INSERT INTO \"pruning_wards\".\"ward_tally\" (ward, entries) VALUES (1, 7)"
        );

        await using var session = await OpenAsync(harness.Factory, North);

        await Assert
            .That(async () => await session.TallyWardEntries())
            .Throws<InvalidOperationException>();

        await Assert
            .That(
                await harness.RowsAsync(
                    "SELECT entries::text FROM \"pruning_wards\".\"ward_tally\""
                )
            )
            .IsEquivalentTo(["7"]);
    }

    // SQLite has no policies, so there the unit names the tenant.
    [Test]
    public async Task The_tenant_that_the_unit_names_holds_on_SQLite()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");

        await harness.ExecuteAsync(ForSqlite(Seed));
        await using var north = await OpenAsync(harness.Factory, North);

        await Assert.That(await north.CloseEmptyWardsOfTenant()).IsEqualTo(1);

        await Assert
            .That(await LeftAsync(harness, isSqlite: true))
            .IsEqualTo("1 Closed, 2 New, 3 New");

        await Assert.That(await north.DeleteEmptyWardsOfTenant()).IsEqualTo(1);
        await Assert.That(await LeftAsync(harness, isSqlite: true)).IsEqualTo("2 New, 3 New");
    }

    [Test]
    public async Task The_tenant_that_the_unit_names_holds_on_PostgreSQL()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var factory = await HeldAsync(harness, isOwner: true);
        await using var north = await OpenAsync(factory, North);

        await Assert.That(await north.CloseEmptyWardsOfTenant()).IsEqualTo(1);
        await Assert.That(await north.DeleteEmptyWardsOfTenant()).IsEqualTo(1);
        await Assert.That(await LeftAsync(harness)).IsEqualTo("2 New, 3 New");
    }

    private static ValueTask<ISession> OpenAsync(ISessionFactory factory, Guid tenant) =>
        factory.OpenSessionAsync(new PruningWardsSessionValues { TenantId = tenant });

    // Sessions of a role without privileges of its own, which owns the tables or is only granted them.
    private static async Task<ISessionFactory> HeldAsync(ProviderHarness harness, bool isOwner)
    {
        var role = $"prune_{Guid.NewGuid():N}";
        await harness.ExecuteAsync(Seed);

        var rights = isOwner
            ? $"""
                ALTER TABLE pruning_wards.ward OWNER TO {role};
                ALTER TABLE pruning_wards.ward_entry OWNER TO {role};
                """
            : $"GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA pruning_wards TO {role};";

        await harness.ExecuteAsync(
            $"""
            CREATE ROLE {role} LOGIN PASSWORD 'prune' NOSUPERUSER NOBYPASSRLS;
            GRANT USAGE ON SCHEMA pruning_wards TO {role};
            {rights}
            """
        );

        return GoodbPostgres.CreateSessionFactory(
            new NpgsqlConnectionStringBuilder(harness.ConnectionString)
            {
                Username = role,
                Password = "prune",
            }.ConnectionString
        );
    }

    private static async Task<string> LeftAsync(ProviderHarness harness, bool isSqlite = false)
    {
        const string Wards =
            "SELECT id || ' ' || status FROM \"pruning_wards\".\"ward\" ORDER BY id";

        return string.Join(", ", await harness.RowsAsync(isSqlite ? ForSqlite(Wards) : Wards));
    }

    // There the module is a part of the name of the table.
    private static string ForSqlite(string sql) => sql.Replace("\".\"", ".");
}
