using System.Data.Common;
using Goodb.Abstractions.Sessions;
using Goodb.Core.Persistence;
using Goodb.Provider.PostgreSql;
using Goodb.Providers.ConformanceTests.Schema.Bonds;
using Goodb.Providers.ConformanceTests.Schema.BondShelf;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 076: a <c>@foreign_key</c> in the schema that <c>EnsureCreated</c> makes, held by each database.
/// </summary>
public sealed class DeclaredForeignKeyConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_row_of_one_tenant_does_not_refer_to_that_of_another_with_the_same_id(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddStudent(1, 7);
        await session.AddStudent(2, 8);
        await session.AddShelfBooking(1, 1, 7, null, null);

        await Assert
            .That(async () => await session.AddShelfBooking(2, 2, 7, null, null))
            .Throws<DbException>();

        await Assert.That(async () => await session.RemoveStudent(1, 7)).Throws<DbException>();
        await Assert.That(await session.RemoveStudent(2, 8)).IsEqualTo(1);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_key_to_a_unique_and_one_to_another_module_are_held(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddStudent(1, 7);
        await session.AddRoom(1, 1, 40);
        await session.AddShelf(3);
        await session.AddShelfBooking(1, 1, 7, 40, 3);

        await Assert
            .That(async () => await session.AddShelfBooking(2, 1, 7, 41, null))
            .Throws<DbException>();

        await Assert
            .That(async () => await session.AddShelfBooking(3, 1, 7, null, 4))
            .Throws<DbException>();

        // 'restrict'.
        await Assert.That(async () => await session.RemoveRoom(1)).Throws<DbException>();
        await Assert.That(async () => await session.RemoveShelf(3)).Throws<DbException>();
    }

    [Test]
    public async Task Set_null_of_a_trait_clears_the_rows_of_each_table_that_takes_it()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await session.AddRoom(1, 1, 40);
            await session.AddLocker(1, 1);
            await session.AddDesk(2, 1);
            await session.RemoveRoom(1);

            var lockers = await session.Lockers().ToListAsync();
            var desks = await session.Desks().ToListAsync();

            return
            [
                string.Join(",", lockers.Select(x => $"{x.Id}:{x.RoomId}")),
                string.Join(",", desks.Select(x => $"{x.Id}:{x.RoomId}")),
            ];
        });

        await Assert.That(string.Join("|", postgres)).IsEqualTo("1:|2:");
        await Assert.That(string.Join("|", sqlite)).IsEqualTo("1:|2:");
    }

    [Test]
    public async Task A_cycle_is_created_held_and_cleared_and_a_cascade_follows_itself()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await session.AddCandle(1, null);
            await session.AddLantern(2, 1);
            await session.PairCandle(1, 2);
            await session.AddFolder(1, null);
            await session.AddFolder(2, 1);
            await session.AddFolder(3, 2);
            await session.AddFolder(4, null);

            var removed = await session.RemoveFolder(1);
            await session.RemoveLantern(2);

            var candles = await session.Candles().ToListAsync();
            var folders = await session.Folders().ToListAsync();

            return
            [
                // The count of a delete has nothing of the rows of the cascade.
                removed.ToString(System.Globalization.CultureInfo.InvariantCulture),
                string.Join(",", folders.Select(x => x.Id)),
                string.Join(",", candles.Select(x => $"{x.Id}:{x.PeerId}")),
            ];
        });

        await Assert.That(string.Join("|", postgres)).IsEqualTo("1|4|1:");
        await Assert.That(string.Join("|", sqlite)).IsEqualTo("1|4|1:");
    }

    // What the guide warns of: neither the check of a key nor its cascade asks the policies.
    [Test]
    public async Task The_check_and_the_cascade_of_PostgreSQL_pass_over_the_policies()
    {
        await using var owner = await ProviderHarness.CreateAsync("postgres");
        var role = $"bond_{Guid.NewGuid():N}";

        await owner.ExecuteAsync(
            $"""
            CREATE ROLE {role} LOGIN PASSWORD 'bonded' NOSUPERUSER NOBYPASSRLS;
            GRANT USAGE ON SCHEMA bonds TO {role};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA bonds TO {role};
            """
        );

        var connection = new NpgsqlConnectionStringBuilder(owner.ConnectionString)
        {
            Username = role,
            Password = "bonded",
        }.ConnectionString;

        await using var sessions = new SessionFactory(GoodbPostgres.CreateDataSource(connection));

        await using var first = await sessions.OpenSessionAsync(
            new BondsSessionValues { BondTenant = 1 }
        );

        await using var second = await sessions.OpenSessionAsync(
            new BondsSessionValues { BondTenant = 2 }
        );

        await first.AddAccount(1, 7);
        await first.AddTicket(1, 1, 7, 1);
        // The account is of the first tenant, which the second does not see.
        await second.AddTicket(2, 1, 7, 2);

        var removed = await first.RemoveAccount(1, 7);
        var left = await second.Tickets().ToListAsync();

        await Assert.That(removed).IsEqualTo(1);
        await Assert.That(left).IsEmpty();

        await Assert
            .That(await owner.RowsAsync("SELECT count(*) FROM bonds.ticket"))
            .IsEquivalentTo(["0"]);
    }

    // A key without the tenant column: tenant 2 can reference tenant 1's unseen row, and tenant 1's delete cascades it.
    [Test]
    public async Task A_key_without_the_tenant_lets_a_session_reference_and_cascade_unseen_rows()
    {
        await using var owner = await ProviderHarness.CreateAsync("postgres");
        var role = $"bond_{Guid.NewGuid():N}";

        await owner.ExecuteAsync(
            $"""
            CREATE ROLE {role} LOGIN PASSWORD 'bonded' NOSUPERUSER NOBYPASSRLS;
            GRANT USAGE ON SCHEMA bonds TO {role};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA bonds TO {role};
            """
        );

        var connection = new NpgsqlConnectionStringBuilder(owner.ConnectionString)
        {
            Username = role,
            Password = "bonded",
        }.ConnectionString;

        await using var sessions = new SessionFactory(GoodbPostgres.CreateDataSource(connection));

        await using var first = await sessions.OpenSessionAsync(
            new BondsSessionValues { BondTenant = 1 }
        );

        await using var second = await sessions.OpenSessionAsync(
            new BondsSessionValues { BondTenant = 2 }
        );

        await first.AddVault(10, 1);
        // Tenant 2 cannot see Vault 10, yet the key without tenant_id accepts it.
        await second.AddVaultNote(1, 2, 10);

        await Assert.That((await second.VaultNotes().ToListAsync()).Count).IsEqualTo(1);

        // Tenant 1 deletes Vault 10; cascade deletes tenant 2's VaultNote even though tenant 1 cannot see it.
        var removed = await first.RemoveVault(10);

        await Assert.That(removed).IsEqualTo(1);
        await Assert.That(await second.VaultNotes().ToListAsync()).IsEmpty();

        await Assert
            .That(await owner.RowsAsync("SELECT count(*) FROM bonds.vault_note"))
            .IsEquivalentTo(["0"]);
    }
}
