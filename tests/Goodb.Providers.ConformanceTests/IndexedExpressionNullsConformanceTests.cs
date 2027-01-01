using System.Data.Common;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Changes;
using Goodb.Migrations.Status;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 106: a <c>unique</c> with <c>distinct_nulls: false</c> over what is computed of a row, on both databases: the
/// whole of the expression is what is null, whichever operator it ends in.
/// </summary>
public sealed class IndexedExpressionNullsConformanceTests
{
    private const string Table =
        "create module shop; create entity Sale { id: Int @primary; shop: Int; first: Int?; second: Int?; code: String? }";

    private const string Columns = "(id, shop, first, second, code)";

    private static readonly string[] Numbers = ["NULL", "1", "2"];

    private static readonly string[] Rows =
    [
        .. Numbers.SelectMany(x => Numbers.Select(y => $"{x}, {y}, 'b'")),
        "NULL, NULL, NULL",
        "2, 2, NULL",
    ];

    /// <summary>The expressions, each of them null for a row that has none of its optional members.</summary>
    public static IEnumerable<string> Expressions() =>
        [
            "(first > 1 && second > 1)",
            "(first > 1 || second > 1)",
            "(!(first > 1))",
            "(!(first > 1 && second > 1))",
            "(first == second)",
            "(first != second)",
            "(first < second)",
            "(first in [1, 2])",
            "(code like \"a%\")",
            "(first + second)",
            "(first - second * 2)",
            "(-first)",
            "(first ?? second)",
            "(shop > 0 ? first : second)",
            "(code + \"-\" + code)",
            "(upper(code))",
            "(contains(code, \"a\"))",
        ];

    [Test]
    [MethodDataSource(nameof(Expressions))]
    public async Task A_second_row_without_a_value_is_refused(string expression)
    {
        string[] texts =
        [
            Table,
            $"alter entity Sale {{ add unique(shop, {expression}, distinct_nulls: false, name: \"by_it\") }}",
            // SQLite makes the table again, with its indexes.
            "alter entity Sale { alter second: Long? }",
        ];

        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();

        foreach (var count in new[] { 2, 3 })
        {
            await Assert
                .That((await ApplyAsync(postgres, texts[..count])).Refusal?.Message)
                .IsNull();

            await sqlite.AppliesAsync(texts[..count]);

            foreach (
                var (run, table) in new (Func<string, Task> Run, string Table)[]
                {
                    (postgres.ExecuteAsync, "shop.sale"),
                    (sqlite.ExecuteAsync, "\"shop.sale\""),
                }
            )
            {
                var insert = $"INSERT INTO {table} {Columns} VALUES";
                var id = count * 100;

                // Each row repeats itself, whichever of its members it lacks.
                foreach (var row in Rows)
                {
                    var shop = ++id;
                    await run($"{insert} ({id}, {shop}, {row})");

                    await Assert
                        .That(async () => await run($"{insert} ({++id}, {shop}, {row})"))
                        .Throws<DbException>()
                        .Because($"{table}: {expression} of {row}");
                }

                // And one with a value is apart from one without.
                await run($"{insert} ({++id}, {count}, NULL, NULL, NULL)");
                await run($"{insert} ({++id}, {count}, 1, 1, 'b')");
            }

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

    // What 'apply' tells to look for the rows with is the query of the rows that the index refuses.
    [Test]
    [Arguments("(first > 1 && second > 1)", "")]
    [Arguments("(first == second)", "")]
    [Arguments("(first > 1 && second > 1)", ", distinct_nulls: false")]
    public async Task The_rows_that_repeat_are_found(string expression, string nulls)
    {
        var added =
            $"alter entity Sale {{ add unique(shop, {expression}{nulls}, name: \"by_it\") }}";

        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();
        await ApplyAsync(postgres, Table);
        await sqlite.AppliesAsync(Table);

        const string rows = Columns + " VALUES (1, 1, 0, 1, NULL), (2, 1, 0, 1, NULL)";
        await postgres.ExecuteAsync("INSERT INTO shop.sale " + rows);
        await sqlite.ExecuteAsync("INSERT INTO \"shop.sale\" " + rows);

        await Assert
            .That((await ApplyAsync(postgres, Table, added)).Refusal?.Code)
            .IsEqualTo("ORM244");

        await Assert
            .That((await sqlite.ApplyAsync(Table, added)).Refusal?.Code)
            .IsEqualTo("ORM244");

        var ofPostgres = QueryOf(Directory(Table, added));
        var ofSqlite = QueryOf(SqliteDirectory(Table, added));

        await Assert.That(await postgres.RowsAsync(ofPostgres)).HasSingleItem().Because(ofPostgres);
        await Assert.That(await sqlite.RowsAsync(ofSqlite)).HasSingleItem().Because(ofSqlite);
    }

    private static string QueryOf(PreparedDirectory directory) =>
        directory
            .InFileOrder.Migrations.SelectMany(x => x.Statements)
            .Select(x => x.Refusal)
            .OfType<RowsThatRefuse>()
            .Single()
            .Query;

    private static async Task<ApplyReport> ApplyAsync(
        AppliedDatabase database,
        params string[] texts
    ) =>
        await new MigrationApplier(database.DataSource, AppliedDatabase.ToolVersion).ApplyAsync(
            Directory(texts),
            allowDestructive: true
        );
}
