using System.Data.Common;
using System.Text.RegularExpressions;
using Goodb.Abstractions.Sessions;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Status;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.IndexedMembers;
using Microsoft.Data.Sqlite;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 106: an index over what an extension computes of a row, on both databases: the units that read the member are
/// answered by it, and a migration keeps it with the body.
/// </summary>
public sealed class IndexedMemberConformanceTests
{
    private const string Table =
        "create module shop; create entity Sale { id: Int @primary; total: Decimal; discount: Decimal?; day: Date; at: LocalDateTime?; made: DateTime?; rate: Double?; size: Long?; code: String; ";

    private const string Net =
        Table + "rules { index((total - (discount ?? 0)), name: \"sale_net_idx\") } }";

    private const string NetChanged =
        "alter entity Sale { remove index(name: \"sale_net_idx\"); "
        + "add index((total - (discount ?? 0) * 2), name: \"sale_net_idx\") }";

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_unit_that_reads_the_member_is_answered_by_its_index(string provider)
    {
        var isPostgres = provider == "postgres";
        var log = new RecordedLog();
        var opened = new List<SqliteConnection>();
        await using var harness = await ProviderHarness.CreateAsync(provider);

        await using var factory = isPostgres
            ? GoodbPostgres.CreateSessionFactory(harness.ConnectionString, log.ForPostgreSql())
            : GoodbSqlite.CreateSessionFactory(
                harness.ConnectionString,
                new SqliteOptions { LoggerFactory = log, ConfigureConnection = opened.Add }
            );

        await using var session = await factory.OpenSessionAsync();

        var units = new (string Index, string Parameter, Func<Task> Run)[]
        {
            ("sale_net_idx", "numeric", async () => await session.ByNet(1m)),
            ("sale_net_idx", "numeric", async () => await session.FromNet(1m)),
            ("sale_net_idx", "numeric", async () => await session.DropByNet(1m)),
            ("sale_size_amount_idx", "text", async () => await session.BySize("big")),
            ("sale_quarter_idx", "integer", async () => await session.ByQuarter(1)),
            ("sale_label_idx", "text", async () => await session.ByLabel("none")),
            ("sale_folded_key", "text", async () => await session.ByFolded("a")),
            ("sale_doubled_idx", "integer", async () => await session.ByDoubled(3)),
        };

        foreach (var (index, parameter, run) in units)
        {
            if (!isPostgres && index == "sale_doubled_idx")
            {
                continue;
            }

            await run();
            var sql = log.Entries.Last(x => x.Properties.ContainsKey("Sql")).Sql;

            var plan = isPostgres
                ? string.Join(
                    '\n',
                    await harness.RowsAsync(
                        "SET plan_cache_mode = force_generic_plan; SET enable_seqscan = off; "
                            + $"PREPARE unit({parameter}) AS {sql}; EXPLAIN EXECUTE unit(NULL)"
                    )
                )
                : await SqlitePlanAsync(opened[^1], sql);

            await Assert.That(plan).Contains(index).Because($"{sql}\n{plan}");

            // A search of the value, and no reading of the whole index.
            await Assert
                .That(plan)
                .Matches(isPostgres ? @"Index Cond: .*\$1" : @"SEARCH .*<expr>[=>]\?")
                .Because(plan);
        }
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Two_rows_that_compute_one_value_are_refused(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var day = new DateOnly(2026, 5, 1);

        await session.AddSale(1, 10m, null, 1, day, "Ab", null);

        await Assert
            .That(async () => await session.AddSale(2, 10m, null, 1, day, "aB", null))
            .Throws<DbException>();

        // 'else discard' meets it as any other unique key.
        await session.KeepSale(3, "AB");

        await Assert
            .That((await session.ByFolded("ab")).Select(x => x.Id).SequenceEqual([1]))
            .IsTrue();

        // Two decimals are one by what they are worth, whatever digits they are written with.
        await session.AddPrice(1, 2m, 3m);

        await Assert.That(async () => await session.AddPrice(2, 1.50m, 4.0m)).Throws<DbException>();

        await session.AddPrice(3, 2m, 3.5m);
    }

    // SC-003.
    [Test]
    public async Task After_a_change_of_the_body_PostgreSql_finds_by_the_index_what_it_finds_without()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await AppliesAsync(database, Net);
        await database.ExecuteAsync(Rows("shop.sale"));
        await AppliesAsync(database, Net, NetChanged);

        const string filter =
            "SELECT id FROM shop.sale WHERE total - COALESCE(discount, '0'::numeric) * '2'::numeric = 6 ORDER BY id";

        var byIndex = await database.RowsAsync("SET enable_seqscan = off; " + filter);

        var without = await database.RowsAsync(
            "SET enable_indexscan = off; SET enable_bitmapscan = off; " + filter
        );

        await Assert
            .That(
                string.Join(
                    '\n',
                    await database.RowsAsync("SET enable_seqscan = off; EXPLAIN " + filter)
                )
            )
            .Contains("sale_net_idx");

        await Assert.That(string.Join(' ', byIndex)).IsEqualTo("2");
        await Assert.That(byIndex).IsEquivalentTo(without);

        await Assert
            .That((await IndexDrift.StatusAsync(database, Net, NetChanged)).Standing)
            .IsEqualTo(Standing.UpToDate);
    }

    [Test]
    [Arguments("(total - (discount ?? 0))")]
    [Arguments("((day.month + 2) / 3)")]
    [Arguments("(id > 10 ? \"it's \\\"big\\\"\" : code)")]
    [Arguments("(discount is null || !(id in [1, 2]) && code like \"a%\")")]
    [Arguments("(total * 2 / 3)")]
    [Arguments("(at.year * 100 + at.hour)")]
    [Arguments("(at.date)")]
    [Arguments("(rate / 3 + id)")]
    [Arguments("(size / 2 + id)")]
    [Arguments("(upper(code) ?? \"\")")]
    [Arguments("(lower(trim(code)) + \"-\" + code)")]
    [Arguments("(-id * 2)")]
    [Arguments("(id % 3 == 1)")]
    [Arguments("(day)")]
    [Arguments("(day + 7 - id)")]
    [Arguments("(day - \"2026-01-01\")")]
    [Arguments("(at - minutes(5) + std.seconds(id))")]
    [Arguments("(made + hours(id))")]
    [Arguments("(length(code) > 3 && day >= \"2026-01-01\")")]
    public async Task A_right_index_is_no_drift_and_lasts_through_each_change(string expression)
    {
        string[] texts =
        [
            Table + "}",
            $"alter entity Sale {{ add index({expression} desc, id, name: \"by_it\"); add index(code, {expression}, name: \"after\") }}",
            "alter entity Sale { rename code to label; rename day to date }",
            // SQLite makes the table again, with its indexes.
            "alter entity Sale { alter discount: Decimal }",
            "rename entity Sale to Order",
        ];

        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();

        foreach (var count in Enumerable.Range(1, texts.Length))
        {
            await AppliesAsync(postgres, texts[..count]);
            await sqlite.AppliesAsync(texts[..count]);

            foreach (
                var status in new[]
                {
                    await IndexDrift.StatusAsync(postgres, texts[..count]),
                    await IndexDrift.StatusAsync(sqlite, texts[..count]),
                }
            )
            {
                await Assert
                    .That(status.Standing)
                    .IsEqualTo(Standing.UpToDate)
                    .Because(string.Join('\n', status.Drift));
            }
        }
    }

    [Test]
    public async Task An_index_over_another_expression_is_drift()
    {
        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();
        await AppliesAsync(postgres, Net);
        await sqlite.AppliesAsync(Net);

        await postgres.ExecuteAsync(
            "DROP INDEX shop.sale_net_idx; CREATE INDEX sale_net_idx ON shop.sale ((total - COALESCE(discount, '1'::numeric)))"
        );

        await sqlite.ExecuteAsync(
            "DROP INDEX sale_net_idx; CREATE INDEX sale_net_idx ON \"shop.sale\" (\"total\")"
        );

        await Assert
            .That((await IndexDrift.StatusAsync(postgres, Net)).Standing)
            .IsNotEqualTo(Standing.UpToDate);

        await Assert
            .That((await IndexDrift.StatusAsync(sqlite, Net)).Standing)
            .IsNotEqualTo(Standing.UpToDate);
    }

    [Test]
    [Arguments("((total - COALESCE(discount, 0::numeric(3, 0))))", false)]
    [Arguments("((total - COALESCE(discount, '0'::numeric)))", true)]
    public async Task PostgreSql_adopts_the_index_of_the_expression_and_no_other(
        string byHand,
        bool isTaken
    )
    {
        const string adopted =
            "alter entity Sale { adopt index((total - (discount ?? 0)), name: \"by_hand\") }";

        await using var database = await AppliedDatabase.CreateAsync();
        await AppliesAsync(database, Table + "}");
        await database.ExecuteAsync($"CREATE INDEX by_hand ON shop.sale {byHand}");

        var report = await ApplyAsync(database, Table + "}", adopted);

        await Assert
            .That(report.Refusal is null)
            .IsEqualTo(isTaken)
            .Because(report.Refusal?.Message ?? "");
    }

    private static string Rows(string table) =>
        $"INSERT INTO {table} (id, total, discount, day, code) VALUES (1, 6, 1, '2026-01-01', 'a'), "
        + "(2, 10, 2, '2026-01-01', 'b'), (3, 8, 2, '2026-01-01', 'c')";

    // The connection of the session has the functions and the collation that the statement names.
    private static async Task<string> SqlitePlanAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "EXPLAIN QUERY PLAN " + sql;

        foreach (var name in Regex.Matches(sql, "@p\\d+").Select(x => x.Value).Distinct())
        {
            command.Parameters.AddWithValue(name, DBNull.Value);
        }

        await using var reader = await command.ExecuteReaderAsync();
        var plan = new List<string>();

        while (await reader.ReadAsync())
        {
            plan.Add(reader.GetString(3));
        }

        return string.Join('\n', plan);
    }

    private static async Task<ApplyReport> ApplyAsync(
        AppliedDatabase database,
        params string[] texts
    ) =>
        await new MigrationApplier(database.DataSource, AppliedDatabase.ToolVersion).ApplyAsync(
            Directory(texts),
            allowDestructive: true
        );

    private static async Task AppliesAsync(AppliedDatabase database, params string[] texts) =>
        await Assert.That((await ApplyAsync(database, texts)).Refusal?.Message).IsNull();
}
