using Goodb.Abstractions.Sessions;
using Goodb.Core.Persistence;
using Goodb.Provider.PostgreSql;
using Goodb.Providers.ConformanceTests.Schema.Quota;
using Npgsql;

namespace Goodb.Providers.ConformanceTests;

// Feature 041: a policy computes with the values of the session, and each session sees what its own values give.
public sealed class ComputedPolicyConformanceTests
{
    [Test]
    public async Task Each_session_sees_the_rows_that_its_values_compute()
    {
        await using var owner = await ProviderHarness.CreateAsync("postgres");
        var role = $"quo_{Guid.NewGuid():N}";

        await owner.ExecuteAsync(
            $"""
            CREATE ROLE {role} LOGIN PASSWORD 'computed' NOSUPERUSER NOBYPASSRLS;
            GRANT USAGE ON SCHEMA quota TO {role};
            GRANT SELECT, INSERT ON ALL TABLES IN SCHEMA quota TO {role};
            INSERT INTO quota.gauge (id, n) VALUES (1, 5), (2, 9), (3, 30);
            INSERT INTO quota.meter (id, n, r) VALUES (1, 20, 0.5), (2, 250, 2.0), (3, -40, 2.0);
            """
        );

        var connection = new NpgsqlConnectionStringBuilder(owner.ConnectionString)
        {
            Username = role,
            Password = "computed",
        }.ConnectionString;

        await using var sessions = new SessionFactory(
            GoodbPostgres.CreateDataSource(connection, new PostgreSqlOptions())
        );

        await using var narrow = await sessions.OpenSessionAsync(
            new QuotaSessionValues
            {
                Headroom = 2,
                Factor = 1,
                Rate = 0,
            }
        );

        await using var wide = await sessions.OpenSessionAsync(
            new QuotaSessionValues
            {
                Headroom = 50,
                Factor = 3,
                Rate = 1.25,
            }
        );

        await Assert.That(await GaugesAsync(narrow)).IsEquivalentTo(IdsOf(2, 3));
        await Assert.That(await GaugesAsync(wide)).IsEquivalentTo(IdsOf(1, 2, 3));
        await Assert.That(await MetersAsync(narrow)).IsEquivalentTo(IdsOf(2));
        await Assert.That(await MetersAsync(wide)).IsEquivalentTo(IdsOf(1, 2));

        await wide.QuotaAddGauge(4, -39);

        await Assert
            .That(async () => await narrow.QuotaAddGauge(5, -39))
            .Throws<PostgresException>();
    }

    private static async Task<List<int>> GaugesAsync(ISession session)
    {
        var ids = new List<int>();

        await foreach (var gauge in session.QuotaGauges())
        {
            ids.Add(gauge.Id);
        }

        return ids;
    }

    private static async Task<List<int>> MetersAsync(ISession session)
    {
        var ids = new List<int>();

        await foreach (var meter in session.QuotaMeters())
        {
            ids.Add(meter.Id);
        }

        return ids;
    }

    private static T[] IdsOf<T>(params T[] ids) => ids;
}
