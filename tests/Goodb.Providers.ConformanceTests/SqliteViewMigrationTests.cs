using Goodb.Migrations.Applying;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>099: the views of migrations on SQLite, by <c>apply</c> and by <c>script</c>.</summary>
public sealed class SqliteViewMigrationTests
{
    private const string Sales = """
        create module sales

        create entity Sale {
          id: Int @primary
          amount: Int
          price: Decimal
          status: String
        }

        create view PaidSale {
          from s in Sale where s.status == "paid" select { s.id; s.amount }
        }

        create view BigSale {
          from p in PaidSale where p.amount > 10 select { p.id; p.amount }
        }

        create view DearSale {
          from s in Sale where s.price > 2.5 select { s.id; twice = s.price * 2 }
        }
        """;

    private const string Rows = """
        sql {
          INSERT INTO "sales.sale" (id, amount, price, status) VALUES (1, 5, '1', 'paid'), (2, 20, '3', 'paid');
        }
        """;

    private const string Big = "SELECT id, amount FROM \"sales.big_sale\"";

    [Test]
    [Arguments("alter entity Sale { alter amount: Long }")]
    [Arguments("alter entity Sale { alter amount: Int @check(amount > 0) }")]
    [Arguments(
        "alter entity Sale { drop status }\nalter view PaidSale { from s in Sale where s.id > 0 select { s.id; s.amount } }"
    )]
    [Arguments(
        "alter entity Sale { rename status to state }\nalter view PaidSale { from s in Sale where s.state == \"paid\" select { s.id; s.amount } }"
    )]
    public async Task A_table_changes_under_its_views(string change)
    {
        await using var database = SqliteAppliedDatabase.Create();

        await database.AppliesAsync(Sales, Rows, "module sales\n" + change);

        await Assert.That(await database.RowsAsync(Big)).IsEquivalentTo(["2|20"]);
    }

    [Test]
    public async Task A_script_gives_the_views_that_apply_gives()
    {
        string[] texts =
        [
            Sales,
            Rows,
            "module sales\nalter entity Sale { add note: String?; rename status to state }\n"
                + "alter view PaidSale { from s in Sale where s.state == \"paid\" select { s.id; s.amount } }",
        ];

        const string Kept = "SELECT name, sql FROM sqlite_schema WHERE type = 'view' ORDER BY name";

        await using var applied = SqliteAppliedDatabase.Create();
        await using var scripted = SqliteAppliedDatabase.Create();
        await applied.AppliesAsync(texts);

        var script = MigrationScript
            .Write(SqliteDirectory(texts).Sequence, "1", allowDestructive: true)
            .Script!;

        await Assert.That(await scripted.RunScriptAsync(script)).IsEqualTo(string.Empty);
        await Assert.That(await scripted.RowsAsync(Big)).IsEquivalentTo(["2|20"]);

        await Assert
            .That(await scripted.RowsAsync(Kept))
            .IsEquivalentTo(await applied.RowsAsync(Kept));
    }

    [Test]
    public async Task A_view_that_no_migration_knows_stops_the_change()
    {
        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(Sales, Rows);
        await database.ExecuteAsync("CREATE VIEW mine AS SELECT id FROM \"sales.big_sale\"");

        var report = await database.ApplyAsync(Sales, Rows, "drop view sales.BigSale");

        await Assert.That(report.Refusal?.Message).Contains("mine");
        await Assert.That(await database.RowsAsync("SELECT id FROM mine")).IsEquivalentTo(["2"]);
    }
}
