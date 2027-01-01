using System.Globalization;
using Goodb.Abstractions.Sessions;
using Goodb.Migrations.Applying;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.CoalesceChains;
using Microsoft.Data.Sqlite;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// #409: a chain of <c>??</c> is one <c>COALESCE</c> with all its values, which is what anybody else writes, so that an
/// index made on one side serves the other.
/// </summary>
public sealed class CoalesceChainConformanceTests
{
    private const string Table =
        "create module shop; create entity Sale { id: Int @primary; a: Int?; b: Int?; c: Int }";

    // What PostgreSQL has of '10.10' and of '10.1' differs in its digits alone.
    private static readonly string[] Values =
    [
        "1 big=5000000000 grouped=3 halved=1.5 single=3 decimal=1.25 divided=0.3125 bound=3 label=tag mail=A@b into=A@b",
        "2 big=4 grouped=4 halved=1.5 single=0.5 decimal=1.2345 divided=0.25 bound=40 label=note mail=C@d into=note",
        "3 big=7 grouped=null halved=1.5 single=null decimal=9.5 divided=0.25 bound=40 label=none mail=text into=text",
        "4 big=16777217 grouped=16777217 halved=8388608.5 single=16777216 decimal=9.5 divided=4194304.25 bound=16777217 label=none mail=text into=text",
    ];

    private static readonly int[] Moments = [1, 5, 9];

    [Test]
    [Arguments("a ?? b ?? c")]
    [Arguments("(a ?? b) ?? c")]
    public async Task The_index_of_somebody_else_over_the_chain_is_adopted(string chain)
    {
        var adopted = $"alter entity Sale {{ adopt index(({chain}), name: \"by_hand\") }}";

        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();
        await AppliesAsync(postgres, Table);
        await sqlite.AppliesAsync(Table);

        await postgres.ExecuteAsync("CREATE INDEX by_hand ON shop.sale (COALESCE(a, b, c))");
        await sqlite.ExecuteAsync("CREATE INDEX by_hand ON \"shop.sale\" (coalesce(a, b, c))");

        await AppliesAsync(postgres, Table, adopted);
        await sqlite.AppliesAsync(Table, adopted);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_query_that_orders_by_the_chain_reads_the_index_of_somebody_else(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        var isPostgres = provider == "postgres";

        await ExecuteAsync(
            harness,
            isPostgres
                ? "DROP INDEX coalesce_chains.visit_moment_idx; CREATE INDEX by_hand ON coalesce_chains.visit (COALESCE(planned, started, created))"
                : "DROP INDEX visit_moment_idx; CREATE INDEX by_hand ON \"coalesce_chains.visit\" (coalesce(planned, started, created))"
        );

        foreach (
            var unit in new Func<ISession, Task>[]
            {
                async x => await x.VisitsInOrder(),
                async x => await x.VisitsInGroupedOrder(),
            }
        )
        {
            var sql = await SentAsync(harness, isPostgres, unit);
            var plan = await PlanAsync(harness, isPostgres, sql);

            await Assert.That(plan).Contains("by_hand").Because($"{sql}\n{plan}");
            await Assert.That(plan).DoesNotContain("Sort").Because(plan);
            await Assert.That(plan).DoesNotContain("TEMP B-TREE").Because(plan);
        }
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Sql_of_somebody_else_reads_the_index_that_the_schema_made(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        var isPostgres = provider == "postgres";
        var table = isPostgres ? "coalesce_chains.visit" : "\"coalesce_chains.visit\"";

        var plan = await PlanAsync(
            harness,
            isPostgres,
            $"SELECT id FROM {table} WHERE COALESCE(planned, started, created) = 3"
        );

        await Assert.That(plan).Contains("visit_moment_idx").Because(plan);
    }

    [Test]
    public async Task A_chain_has_the_value_of_its_first_side_that_has_one()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await session.AddVisit(1, 3, 2, 1, 5_000_000_000, null, 0.5f);
            await session.DescribeVisit(1, 1.25m, 1.2345m, "tag", "note", "A@b", "C@d");
            await session.AddVisit(2, null, 4, 1, null, null, 0.5f);
            await session.DescribeVisit(2, null, 1.2345m, null, "note", null, "C@d");
            await session.AddVisit(3, null, null, 1, null, null, null);

            // One more than what a Float holds exactly.
            await session.AddVisit(4, 16_777_217, null, 1, null, null, null);

            var values = await session.VisitValues(40, 9.5m, "text");

            return
            [
                .. values.Select(x =>
                    $"{x.Id} big={x.Widened} grouped={Shown(x.Grouped)} halved={Shown(x.Halved)} "
                    + $"single={Shown(x.ThroughSingle)} decimal={Shown(x.Decimal)} divided={Shown(x.Divided)} "
                    + $"bound={x.Bound} label={x.Labelled} mail={x.OfColumnType} into={x.IntoColumnType}"
                ),
            ];
        });

        await Assert.That(string.Join('\n', postgres)).IsEqualTo(string.Join('\n', Values));
        await Assert.That(string.Join('\n', sqlite)).IsEqualTo(string.Join('\n', Values));
    }

    [Test]
    public async Task A_chain_fills_what_is_missing_in_an_upsert()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await session.AddVisit(1, null, null, 9, null, null, null);
            await session.AddVisit(2, null, null, 9, null, null, null);
            await session.AddVisit(3, 1, null, 9, null, null, null);
            await session.FillVisit(1, null, null);
            await session.FillVisit(2, null, 5);
            await session.FillVisit(3, 4, 5);

            var found = new List<string>();

            foreach (var moment in Moments)
            {
                found.Add(
                    $"{moment}: {string.Join(',', (await session.VisitsAt(moment)).Select(x => x.Id))}"
                );
            }

            return found;
        });

        string[] expected = ["1: 3", "5: 2", "9: 1"];

        await Assert.That(string.Join('\n', postgres)).IsEqualTo(string.Join('\n', expected));
        await Assert.That(string.Join('\n', sqlite)).IsEqualTo(string.Join('\n', expected));
    }

    private static async Task AppliesAsync(AppliedDatabase database, params string[] texts)
    {
        var report = await new MigrationApplier(
            database.DataSource,
            AppliedDatabase.ToolVersion
        ).ApplyAsync(Directory(texts));

        await Assert.That(report.Refusal?.Message).IsNull();
    }

    private static string Shown(IFormattable? value) =>
        value switch
        {
            null => "null",
            decimal x => x.ToString("0.############", CultureInfo.InvariantCulture),
            _ => value.ToString(null, CultureInfo.InvariantCulture),
        };

    private static async Task<string> SentAsync(
        ProviderHarness harness,
        bool isPostgres,
        Func<ISession, Task> unit
    )
    {
        using var log = new RecordedLog();

        await using var factory = isPostgres
            ? GoodbPostgres.CreateSessionFactory(harness.ConnectionString, log.ForPostgreSql())
            : GoodbSqlite.CreateSessionFactory(harness.ConnectionString, log.ForSqlite());

        await using var session = await factory.OpenSessionAsync();
        await unit(session);

        return log.Entries.Last(x => x.Properties.ContainsKey("Sql")).Sql;
    }

    private static async Task ExecuteAsync(ProviderHarness harness, string sql)
    {
        await using var connection = Connection(harness);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<string> PlanAsync(
        ProviderHarness harness,
        bool isPostgres,
        string sql
    )
    {
        await using var connection = Connection(harness);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();

        command.CommandText = isPostgres
            ? "SET enable_seqscan = off; SET enable_bitmapscan = off; EXPLAIN (COSTS OFF) " + sql
            : "EXPLAIN QUERY PLAN " + sql;

        await using var reader = await command.ExecuteReaderAsync();
        var lines = new List<string>();

        while (await reader.ReadAsync())
        {
            lines.Add(reader.GetString(isPostgres ? 0 : 3));
        }

        return string.Join('\n', lines);
    }

    private static System.Data.Common.DbConnection Connection(ProviderHarness harness) =>
        harness.ConnectionString.Contains("Data Source", StringComparison.Ordinal)
            ? new SqliteConnection(harness.ConnectionString)
            : new Npgsql.NpgsqlConnection(harness.ConnectionString);
}
