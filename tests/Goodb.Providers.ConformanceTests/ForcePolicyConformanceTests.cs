using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Sessions;
using Goodb.Core.Persistence;
using Goodb.Provider.PostgreSql;
using Goodb.Providers.ConformanceTests.Schema.Forced;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

// Feature 082: a forced policy holds a non-superuser, non-BYPASSRLS table owner too, while an unforced policy does not.
public sealed class ForcePolicyConformanceTests
{
    private const string RefusedByPolicy = "42501";

    private const string UniqueViolation = "23505";

    private static readonly Guid North = new("11111111-1111-1111-1111-111111111111");

    private static readonly Guid South = new("22222222-2222-2222-2222-222222222222");

    [Test]
    public async Task Owner_without_superuser_or_bypassrls_is_accepted_and_reads_only_its_tenant_on_forced_tables()
    {
        await using var db = await CreateOwnerDatabaseAsync();

        await using (var north = await db.OpenAsync(North))
        {
            await north.ForcedAddVenue(1, "North Hall", new HashSet<string> { "north-tag" });
        }

        await using (var south = await db.OpenAsync(South))
        {
            await south.ForcedAddVenue(2, "South Hall", new HashSet<string> { "south-tag" });
        }

        // Goodb session accepts the non-superuser table owner for a forced table and isolates both the table and its collection table.
        await using (var north = await db.OpenAsync(North))
        {
            var venues = await ListAsync(north.ForcedVenues());

            await Assert.That(venues.Select(x => x.Id)).IsEquivalentTo([1]);
            await Assert.That(venues.Single().Tags).IsEquivalentTo(["north-tag"]);
        }

        await using (var south = await db.OpenAsync(South))
        {
            var venues = await ListAsync(south.ForcedVenues());

            await Assert.That(venues.Select(x => x.Id)).IsEquivalentTo([2]);
            await Assert.That(venues.Single().Tags).IsEquivalentTo(["south-tag"]);
        }

        // Raw SQL as the table owner with no tenant sees zero rows in both the forced table and its collection table.
        await Assert
            .That(await db.OwnerIdsAsync("SELECT id FROM forced.venue ORDER BY id"))
            .IsEmpty();

        await Assert
            .That(
                await db.OwnerIdsAsync("SELECT venue_id FROM forced.venue_tags ORDER BY venue_id")
            )
            .IsEmpty();

        // Raw SQL as the table owner inserting a collection item for another tenant is refused by RLS.
        var refused = await Assert
            .That(async () =>
                await db.ExecuteAsOwnerWithTenantAsync(
                    North,
                    "INSERT INTO forced.venue_tags (venue_id, value) VALUES (2, 'planted')"
                )
            )
            .Throws<PostgresException>();

        await Assert.That(refused!.SqlState).IsEqualTo(RefusedByPolicy);
    }

    [Test]
    public async Task Owner_sees_all_rows_without_force_and_Goodb_session_refuses_owner_there()
    {
        await using var db = await CreateOwnerDatabaseAsync();

        await db.Superuser.ExecuteAsync(
            $"""
            INSERT INTO forced.unforced_note (id, tenant_id, body) VALUES
              (1, '{North}', 'n1'),
              (2, '{South}', 's1');
            """
        );

        // Without FORCE, raw SQL as the table owner sees every tenant's rows.
        await Assert
            .That(await db.OwnerIdsAsync("SELECT id FROM forced.unforced_note ORDER BY id"))
            .IsEquivalentTo([1, 2]);

        // Goodb refuses the owner on the unforced table because row_security_active is false.
        await using var session = await db.OpenAsync(North);

        var refusal = await Assert
            .That(async () => await ListAsync(session.UnforcedNotes()))
            .Throws<InvalidOperationException>();

        await Assert.That(refusal!.Message).Contains("is not held by the policy");
    }

    [Test]
    public async Task Superuser_and_bypassrls_roles_are_still_refused_on_a_forced_table()
    {
        await using var db = await CreateOwnerDatabaseAsync();
        var bypassRole = $"byp_{Guid.NewGuid():N}";

        await db.Superuser.ExecuteAsync(
            $"""
            CREATE ROLE {bypassRole} LOGIN PASSWORD 'bypass' NOSUPERUSER BYPASSRLS;
            GRANT USAGE ON SCHEMA forced TO {bypassRole};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA forced TO {bypassRole};
            """
        );

        await using var superSource = GoodbPostgres.CreateDataSource(db.Superuser.ConnectionString);
        var superFactory = new SessionFactory(superSource);

        await using (
            var superSession = await superFactory.OpenSessionAsync(
                new ForcedSessionValues { TenantId = North }
            )
        )
        {
            var refusal = await Assert
                .That(async () => await ListAsync(superSession.ForcedVenues()))
                .Throws<InvalidOperationException>();

            await Assert.That(refusal!.Message).Contains("is not held by the policy");
        }

        var bypassConnection = new NpgsqlConnectionStringBuilder(db.Superuser.ConnectionString)
        {
            Username = bypassRole,
            Password = "bypass",
            Timeout = 10,
        }.ConnectionString;

        await using var bypassSource = GoodbPostgres.CreateDataSource(bypassConnection);
        var bypassFactory = new SessionFactory(bypassSource);

        await using var bypassSession = await bypassFactory.OpenSessionAsync(
            new ForcedSessionValues { TenantId = North }
        );

        var bypassRefusal = await Assert
            .That(async () => await ListAsync(bypassSession.ForcedVenues()))
            .Throws<InvalidOperationException>();

        await Assert.That(bypassRefusal!.Message).Contains("is not held by the policy");
    }

    [Test]
    public async Task Primary_key_and_foreign_key_still_see_every_row_under_force()
    {
        await using var db = await CreateOwnerDatabaseAsync();

        await using (var north = await db.OpenAsync(North))
        {
            await north.ForcedAddVenue(1, "North Hall", new HashSet<string>());
            await north.ForcedAddBooking(10, 1);
        }

        // Primary key sees North's id=1 even when South cannot read it.
        await using (var south = await db.OpenAsync(South))
        {
            var duplicate = await Assert
                .That(async () => await south.ForcedAddVenue(1, "Collision", new HashSet<string>()))
                .Throws<PostgresException>();

            await Assert.That(duplicate!.SqlState).IsEqualTo(UniqueViolation);

            // Valid booking for South's own venue succeeds, and North's booking stays invisible.
            await south.ForcedAddVenue(2, "South Hall", new HashSet<string>());
            await south.ForcedAddBooking(20, 2);

            var bookings = await ListAsync(south.ForcedBookings());

            await Assert.That(bookings.Select(x => x.Id)).IsEquivalentTo([20]);
        }
    }

    [Test]
    public async Task Owner_with_session_values_keeps_all_commands_when_for_role_policy_exists_beside_forced_policy()
    {
        await using var db = await CreateOwnerDatabaseAsync();

        await using var north = await db.OpenAsync(North);
        await north.ForcedAddDispatch(1, "initial");
        await north.ForcedRenameDispatch(1, "updated");

        var seen = await ListAsync(north.ForcedDispatches());

        await Assert.That(seen.Single().Body).IsEqualTo("updated");

        var deleted = await north.ForcedDropDispatch(1);

        await Assert.That(deleted).IsEqualTo(1);
    }

    [Test]
    public async Task Sqlite_runs_forced_postgres_policy_without_error()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");

        await using var session = await harness.Factory.OpenSessionAsync(
            new ForcedSessionValues { TenantId = North }
        );

        await session.ForcedAddVenue(1, "Sqlite Hall", new HashSet<string> { "t1" });
        var venues = await ListAsync(session.ForcedVenues());

        await Assert.That(venues.Single().Name).IsEqualTo("Sqlite Hall");
    }

    private static async Task<ForcedOwnerDatabase> CreateOwnerDatabaseAsync()
    {
        var superuser = await ProviderHarness.CreateAsync("postgres");
        var role = $"own_{Guid.NewGuid():N}";

        await superuser.ExecuteAsync(
            $"""
            CREATE ROLE {role} LOGIN PASSWORD 'forced' NOSUPERUSER NOBYPASSRLS;
            ALTER SCHEMA forced OWNER TO {role};
            ALTER TABLE forced.venue OWNER TO {role};
            ALTER TABLE forced.venue_tags OWNER TO {role};
            ALTER TABLE forced.booking OWNER TO {role};
            ALTER TABLE forced.unforced_note OWNER TO {role};
            ALTER TABLE forced.forced_dispatch OWNER TO {role};
            """
        );

        var ownerConnection = new NpgsqlConnectionStringBuilder(superuser.ConnectionString)
        {
            Username = role,
            Password = "forced",
            MaxPoolSize = 1,
            NoResetOnClose = true,
            Timeout = 10,
        }.ConnectionString;

        var dataSource = GoodbPostgres.CreateDataSource(ownerConnection);

        return new ForcedOwnerDatabase(
            superuser,
            ownerConnection,
            dataSource,
            new SessionFactory(dataSource)
        );
    }

    private static async Task<List<T>> ListAsync<T>(IAsyncEnumerable<T> rows)
    {
        var list = new List<T>();

        await foreach (var row in rows)
        {
            list.Add(row);
        }

        return list;
    }

    private sealed class ForcedOwnerDatabase(
        ProviderHarness superuser,
        string ownerConnection,
        IDataSource dataSource,
        ISessionFactory sessions
    ) : IAsyncDisposable
    {
        public ProviderHarness Superuser => superuser;

        public ValueTask<ISession> OpenAsync(Guid tenant) =>
            sessions.OpenSessionAsync(new ForcedSessionValues { TenantId = tenant });

        public async Task<List<int>> OwnerIdsAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(ownerConnection);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            await using var reader = await command.ExecuteReaderAsync();
            var ids = new List<int>();

            while (await reader.ReadAsync())
            {
                ids.Add(reader.GetInt32(0));
            }

            return ids;
        }

        public async Task ExecuteAsOwnerWithTenantAsync(Guid tenant, string sql)
        {
            await using var connection = new NpgsqlConnection(ownerConnection);
            await connection.OpenAsync();
            await using var transaction = await connection.BeginTransactionAsync();

            await using var setting = new NpgsqlCommand(
                "SELECT set_config('forced.tenant_id', $1, true)",
                connection,
                transaction
            );

            setting.Parameters.Add(new NpgsqlParameter { Value = tenant.ToString() });
            await setting.ExecuteNonQueryAsync();

            await using var command = new NpgsqlCommand(sql, connection, transaction);
            await command.ExecuteNonQueryAsync();
            await transaction.CommitAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await dataSource.DisposeAsync();
            await superuser.DisposeAsync();
        }
    }
}
