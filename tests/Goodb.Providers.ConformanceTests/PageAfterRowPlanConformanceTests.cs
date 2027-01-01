using System.Globalization;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.PagePositions;
using Microsoft.Data.Sqlite;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// 122: an index over the keys finds where the page begins. The rows before it are not read, which a filter over the rows of
/// the index would do.
/// </summary>
public sealed class PageAfterRowPlanConformanceTests
{
    private const int Posts = 20000;

    // Four posts in each minute.
    private static readonly string FillingOfPostgres = $"""
        INSERT INTO "page_positions"."writer" ("id", "name") VALUES (1, 'Ana');
        INSERT INTO "page_positions"."post"
          ("id", "code", "at", "day", "wall", "size", "rate", "price", "name", "label", "done", "author_id")
        SELECT n, gen_random_uuid(), TIMESTAMPTZ '2026-01-01 00:00:00Z' + (n / 4) * INTERVAL '1 minute', '2026-01-01',
          '2026-01-01', n % 3, 0, n / 4, '', '', false, 1
        FROM generate_series(1, {Posts}) n;
        ANALYZE;
        """;

    private static readonly DateTime Middle = new DateTime(
        2026,
        1,
        1,
        0,
        0,
        0,
        DateTimeKind.Utc
    ).AddMinutes(Posts / 8);

    private static readonly Dictionary<string, Func<ISession, Task>> Pages = new()
    {
        ["forward"] = async x => await x.PageByTime(Middle, Posts / 2),
        ["backward"] = async x => await x.PageBackInTime(Middle, Posts / 2),
        ["mixed"] = async x => await x.PageMixed(Middle, 1, Posts / 2),
        ["computed"] = async x => await x.PageByLength(3, Posts / 2),
        ["uuid"] = async x => await x.PageByDay(new DateOnly(2026, 1, 1), Guid.Empty),
        ["decimal"] = async x => await x.PageByPrice(Posts / 8, Posts / 2),
    };

    private static readonly string At = $"TIMESTAMPTZ '{Middle:O}'";

    [Test]
    [Arguments("forward", "(ROW(at, id) > ROW(")]
    [Arguments("backward", "(ROW(at, id) < ROW(")]
    [Arguments("mixed", "(at <= ")]
    [Arguments("decimal", "(ROW(price, id) > ROW(")]
    public async Task PostgreSql_begins_at_the_position(string page, string condition)
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await harness.ExecuteAsync(FillingOfPostgres);

        var sql = await SentAsync(harness, page, isPostgreSql: true);

        var bound = page switch
        {
            "mixed" => sql.Replace("$1", At).Replace("$2", "1").Replace("$3", $"{Posts / 2}"),
            "decimal" => sql.Replace("$1", $"{Posts / 8}::numeric").Replace("$2", $"{Posts / 2}"),
            _ => sql.Replace("$1", At).Replace("$2", $"{Posts / 2}"),
        };

        var plan = string.Join(
            '\n',
            await harness.RowsAsync("EXPLAIN (ANALYZE, COSTS OFF, TIMING OFF) " + bound)
        );

        var index = plan.Split('\n')
            .Single(x => x.Contains("Index Cond:", StringComparison.Ordinal));

        using var all = Assert.Multiple();
        await Assert.That(index).Contains(condition).Because(plan);
        await Assert.That(plan).DoesNotContain("Seq Scan");

        // The rows that tie in the first key are looked at, and no more.
        var removed = plan.Split('\n')
            .SingleOrDefault(x => x.Contains("Removed by Filter", StringComparison.Ordinal));

        await Assert
            .That(
                removed is null ? 0 : int.Parse(removed.Split(':')[1], CultureInfo.InvariantCulture)
            )
            .IsLessThanOrEqualTo(4)
            .Because(plan);
    }

    // The key of an Int is the number of the row, which SQLite does not seek as a part of a pair: it begins at the first key.
    [Test]
    [Arguments("forward", "(at>?)")]
    [Arguments("backward", "(at<?)")]
    [Arguments("mixed", "(at<?)")]
    [Arguments("decimal", "(price>?)")]
    [Arguments("computed", "(<expr>>?)")]
    [Arguments("uuid", "((day,code)>(?,?))")]
    public async Task Sqlite_begins_at_the_position(string page, string condition)
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        var sql = await SentAsync(harness, page, isPostgreSql: false);

        await using var connection = new SqliteConnection(harness.ConnectionString);
        await connection.OpenAsync();

        // Planning the statement needs the name only; nothing is compared.
        connection.CreateCollation("goodb_decimal", string.CompareOrdinal);
        await using var command = connection.CreateCommand();
        command.CommandText = "EXPLAIN QUERY PLAN " + sql;
        await using var reader = await command.ExecuteReaderAsync();
        var steps = new List<string>();

        while (await reader.ReadAsync())
        {
            steps.Add(reader.GetString(3));
        }

        var plan = string.Join('\n', steps);

        // One search, and no sort after it.
        await Assert.That(steps.Count).IsEqualTo(1).Because(plan);
        await Assert.That(plan).StartsWith("SEARCH").And.Contains(condition);
    }

    // The very statement that the session sends.
    private static async Task<string> SentAsync(
        ProviderHarness harness,
        string page,
        bool isPostgreSql
    )
    {
        using var log = new RecordedLog();

        await using var factory = isPostgreSql
            ? GoodbPostgres.CreateSessionFactory(harness.ConnectionString, log.ForPostgreSql())
            : GoodbSqlite.CreateSessionFactory(harness.ConnectionString, log.ForSqlite());

        await using var session = await factory.OpenSessionAsync();
        await Pages[page](session);

        return log.Entries.Single(x => x.Properties.ContainsKey("Sql")).Sql;
    }
}
