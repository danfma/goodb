using Goodb.Migrations.Recording;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>079 on SQLite: the checks of the sizes through migrations, over rows that stay.</summary>
public sealed class SqliteSizedMigrationTests
{
    private const string Created = """
        create module sized;
        create entity Account {
          id: String(8) @primary;
          name: String(20);
          price: Decimal(10, 2);
          lines: List<record { sku: String(4); price: Decimal(5, 2); }>(table: "account_lines");
        }
        create entity Note { id: Int @primary; account: Account; }
        """;

    private const string Rows = """
        INSERT INTO "sized.account" VALUES ('a', 'Ada', '1.50');
        INSERT INTO "sized.note" VALUES (1, 'a');
        INSERT INTO account_lines (account_id, position, sku, price) VALUES ('a', 0, 'abcd', '1.25');
        """;

    [Test]
    public async Task A_larger_size_keeps_the_rows_and_takes_longer_ones()
    {
        const string Larger = """
            module sized;
            alter entity Account {
              alter id: String(12) @primary;
              alter name: String;
              alter price: Decimal(12, 3);
              alter lines: List<record { sku: String(6); price: Decimal(5, 2); }>(table: "account_lines");
            }
            """;

        await using var database = await WithRowsAsync();

        await database.AppliesAsync(Created, Larger);

        await Assert.That(await database.DifferenceAsync(Created, Larger)).IsEmpty();

        await Assert
            .That(await database.RowsAsync("SELECT account_id, sku FROM account_lines"))
            .IsEquivalentTo(["a|abcd"]);

        await database.ExecuteAsync(
            "INSERT INTO \"sized.account\" VALUES ('abcdefghijkl', 'a name of more than twenty', '1.505')"
        );

        await database.ExecuteAsync(
            "INSERT INTO account_lines (account_id, position, sku, price) VALUES ('a', 1, 'abcdef', '1')"
        );

        await Assert
            .That(async () =>
                await database.ExecuteAsync(
                    "INSERT INTO \"sized.account\" VALUES ('abcdefghijklm', 'a', '1')"
                )
            )
            .Throws<Exception>();
    }

    [Test]
    [Arguments("alter name: String(10);")]
    [Arguments("alter price: Decimal(10, 1);")]
    [Arguments(
        "alter lines: List<record { sku: String(3); price: Decimal(5, 2); }>(table: \"account_lines\");"
    )]
    public async Task A_smaller_size_is_refused_and_leaves_the_rows(string change)
    {
        await using var database = await WithRowsAsync();
        var before = await database.EverythingAsync();

        await Assert
            .That(async () =>
                await database.AppliesAsync(
                    Created,
                    $"module sized; alter entity Account {{ {change} }}"
                )
            )
            .Throws<Exception>();

        await Assert.That(await database.EverythingAsync()).IsEquivalentTo(before);
    }

    // Item 4: baseline of a SQLite database created by hand with varchar(n) and numeric(p,s), then widening keeps rows.
    [Test]
    public async Task A_database_with_varchar_and_numeric_columns_takes_a_baseline_and_widens()
    {
        const string Initial = """
            create module sized;
            create entity Account { id: String(8) @primary; name: String(20); price: Decimal(10, 2); }
            """;

        const string Wider = """
            module sized;
            alter entity Account {
              alter name: String(40);
              alter price: Decimal(12, 2);
            }
            """;

        await using var database = SqliteAppliedDatabase.Create();

        await database.ExecuteAsync(
            """
            CREATE TABLE "sized.account" (
              id varchar(8) PRIMARY KEY,
              name varchar(20) NOT NULL,
              price numeric(10,2) NOT NULL
            );
            INSERT INTO "sized.account" VALUES ('a', 'Ada', '1.50');
            """
        );

        var directory = SqliteDirectory(Initial, Wider);

        var baseline = await new MigrationRecorder(
            directory,
            database.DataSource,
            SqliteAppliedDatabase.ToolVersion
        ).BaselineAsync(through: 1);

        await Assert.That(baseline.Refusal?.Message).IsNull();

        var applied = await database.ApplyAsync(directory);

        await Assert.That(applied.Refusal?.Message).IsNull();

        var rows = await database.RowsAsync(
            "SELECT id, name, CAST(price AS TEXT) FROM \"sized.account\""
        );

        await Assert.That(rows.Single()).IsEqualTo("a|Ada|1.5");

        await database.ExecuteAsync(
            $"INSERT INTO \"sized.account\" VALUES ('b', '{new string('x', 40)}', '2.50')"
        );

        await Assert
            .That(async () =>
                await database.ExecuteAsync(
                    $"INSERT INTO \"sized.account\" VALUES ('c', '{new string('x', 41)}', '2.50')"
                )
            )
            .Throws<Exception>();
    }

    // 084: widening a sized primary key keeps @when_deleted(delete) and @when_deleted(null) across SQLite rebuilds.
    [Test]
    public async Task Widening_a_sized_key_keeps_when_deleted_rules()
    {
        const string Initial = """
            create module sized;
            create entity Account { id: String(8) @primary; }
            create entity CascadeNote { id: Int @primary; account: Account @when_deleted(delete); }
            create entity NullNote { id: Int @primary; account: Account? @when_deleted(null); }
            """;

        const string Wider = """
            module sized;
            alter entity Account { alter id: String(12) @primary; }
            """;

        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(Initial);

        await database.ExecuteAsync(
            """
            INSERT INTO "sized.account" VALUES ('a');
            INSERT INTO "sized.cascade_note" VALUES (1, 'a');
            INSERT INTO "sized.null_note" VALUES (1, 'a');
            """
        );

        await database.AppliesAsync(Initial, Wider);

        await Assert.That(await database.DifferenceAsync(Initial, Wider)).IsEmpty();

        await database.ExecuteAsync(
            "PRAGMA foreign_keys = ON; DELETE FROM \"sized.account\" WHERE id = 'a';"
        );

        await Assert
            .That(await database.RowsAsync("SELECT count(*) FROM \"sized.cascade_note\""))
            .IsEquivalentTo(["0"]);

        await Assert
            .That(
                await database.RowsAsync("SELECT account_id FROM \"sized.null_note\" WHERE id = 1")
            )
            .IsEquivalentTo(["NULL"]);
    }

    private static async Task<SqliteAppliedDatabase> WithRowsAsync()
    {
        var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(Created);
        await database.ExecuteAsync(Rows);

        return database;
    }
}
