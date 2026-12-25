using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.Money;
using Microsoft.Data.Sqlite;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>The collation that lets SQLite compare the <c>TEXT</c> of a <c>Decimal</c> by its value.</summary>
public sealed class SqliteDecimalTests
{
    // Text written by another tool into the column: what is not a number, and numbers beyond a decimal.
    private const string ForeignRows = """
        INSERT INTO "money.product" ("id", "price", "stock") VALUES
            (1, 'abc', 0), (2, '10', 0), (3, '', 0), (4, '1e2', 0), (5, '1e40', 0), (6, ' 9 ', 0),
            (7, 'ABD', 0), (8, '-1e40', 0), (9, x'00', 0), (10, '2', 0), (11, char(0xD800), 0)
        """;

    [Test]
    public async Task Text_that_is_not_a_number_sorts_after_every_number_by_its_bytes()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        await Execute(harness, ForeignRows);
        await using var session = await harness.Factory.OpenSessionAsync();

        var ordered = await session.ProductIdsByPrice().ToListAsync();
        var above = await session.ProductIdsAbove(10m).ToListAsync();

        // Numbers: -1e40, 2, ' 9 ', 10, 1e2, 1e40. Then '', ABD, abc, the unpaired surrogate; a blob is after all text.
        await Assert
            .That(string.Join(' ', ordered.Select(x => x.Id)))
            .IsEqualTo("8 10 6 2 4 5 3 7 1 11 9");

        await Assert.That(string.Join(' ', above.Select(x => x.Id))).IsEqualTo("4 5 3 7 1 11 9");

        // Reading such a row fails in the driver with an exception, as before; the process survives the filter.
        await Assert.That(await session.Priced(10m).ToListAsync()).Count().IsEqualTo(1);
    }

    [Test]
    public async Task Table_created_by_an_earlier_version_still_compares_numerically()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");

        await Execute(
            harness,
            """
            DROP TABLE "money.product";
            CREATE TABLE "money.product" ("id" INTEGER PRIMARY KEY, "price" TEXT NOT NULL, "stock" INTEGER NOT NULL);
            """
        );

        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddProduct(1, 9m);
        await session.AddProduct(2, 100m);
        await session.AddProduct(3, 10m);

        var all = await session.ProductsByPrice().ToListAsync();
        var above = await session.Above(9.5m).ToListAsync();

        await Assert.That(string.Join(' ', all.Select(x => x.Id))).IsEqualTo("1 3 2");
        await Assert.That(string.Join(' ', above.Select(x => x.Id))).IsEqualTo("3 2");
    }

    [Test]
    [Arguments("""SELECT "id" FROM "money.ledger" WHERE "amount" COLLATE goodb_decimal > '1'""")]
    [Arguments("""SELECT "id" FROM "money.ledger" WHERE "amount" COLLATE goodb_decimal = '1'""")]
    [Arguments("""SELECT "label" FROM "money.tariff" WHERE "id" COLLATE goodb_decimal = '1'""")]
    public async Task Index_that_Goodb_creates_serves_the_filter(string sql)
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        await using var connection = new SqliteConnection(harness.ConnectionString);
        await connection.OpenAsync();

        // Planning the statement needs the name only; nothing is compared.
        connection.CreateCollation("goodb_decimal", string.CompareOrdinal);
        await using var command = connection.CreateCommand();
        command.CommandText = "EXPLAIN QUERY PLAN " + sql;
        await using var reader = await command.ExecuteReaderAsync();
        await reader.ReadAsync();

        await Assert.That(reader.GetString(3)).Contains("USING");
        await Assert.That(reader.GetString(3)).Contains("INDEX sqlite_autoindex");
    }

    // A real file: on a shared in-memory database, connections share more than another program could.
    [Test]
    public async Task Another_tool_reads_the_rows_but_cannot_compare_them()
    {
        var file = Path.Combine(Path.GetTempPath(), $"goodb_{Guid.NewGuid():N}.db");
        var connectionString = $"Data Source={file};Pooling=False";

        try
        {
            await using (var factory = GoodbSqlite.CreateSessionFactory(connectionString))
            {
                await GoodbSqlite.EnsureCreatedAsync(connectionString);
                await using var session = await factory.OpenSessionAsync();
                await session.AddProduct(1, 9m);
            }

            await using var connection = new SqliteConnection(connectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();

            command.CommandText = """SELECT "price" FROM "money.product" """;
            await Assert.That(await command.ExecuteScalarAsync()).IsEqualTo("9.0");

            command.CommandText = """SELECT "price" FROM "money.product" WHERE "price" > '1'""";

            await Assert
                .That(async () => await command.ExecuteScalarAsync())
                .Throws<SqliteException>()
                .WithMessageContaining("no such collation sequence: goodb_decimal");
        }
        finally
        {
            File.Delete(file);
        }
    }

    private static async Task Execute(ProviderHarness harness, string sql)
    {
        await using var connection = new SqliteConnection(
            harness.ConnectionString + ";Pooling=False"
        );

        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }
}
