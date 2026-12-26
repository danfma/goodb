using Goodb.Migrations.Changes;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// 031: what PostgreSQL does with names that are exchanged. It refuses to give a table a name that another still has, so
/// whoever applies such a migration passes through a third name, and the rows stay with their table.
/// </summary>
public sealed class ExchangedNameConformanceTests
{
    private const string DuplicateTable = "42P07";

    [Test]
    public async Task Two_tables_exchange_their_names_through_a_third_one()
    {
        var before = LoweredSchema.Of(Tables("t1", "t2"));
        await using var database = await ChangedDatabase.CreateAsync(before);
        await database.ExecuteAsync("INSERT INTO app.t1 VALUES (1); INSERT INTO app.t2 VALUES (2)");
        var (first, second) = (before.Table("First"), before.Table("Second"));

        var (_, refused) = await database.RefusedAsync(new RenameTable(first, "t2"));

        await database.RunAsync(
            new RenameTable(first, "aside"),
            new RenameTable(second, "t1"),
            new RenameTable(first with { Name = "aside" }, "t2")
        );

        await Assert.That(refused.SqlState).IsEqualTo(DuplicateTable);
        await Assert.That(await database.RowsAsync("SELECT id FROM app.t2")).IsEquivalentTo(["1"]);
        await Assert.That(await database.RowsAsync("SELECT id FROM app.t1")).IsEquivalentTo(["2"]);
    }

    // Two modules that exchange their schemas move each table where one of its name still is.
    [Test]
    public async Task Two_tables_of_one_name_exchange_their_schemas_through_a_third_name()
    {
        var before = LoweredSchema.Of(Module("a", "x"), Module("b", "y"));
        await using var database = await ChangedDatabase.CreateAsync(before);
        await database.ExecuteAsync("INSERT INTO x.item VALUES (1); INSERT INTO y.item VALUES (2)");
        var (first, second) = (before.Table("a.Item"), before.Table("b.Item"));

        var (_, refused) = await database.RefusedAsync(new MoveTable(first, "y"));

        // The keys go aside too: their names are of the schema, as those of the tables are.
        await database.ExecuteAsync("ALTER TABLE x.item RENAME CONSTRAINT item_pkey TO aside_pkey");

        await database.RunAsync(
            new RenameTable(first, "aside"),
            new MoveTable(first with { Name = "aside" }, "y"),
            new MoveTable(second, "x"),
            new RenameTable(first with { Schema = "y", Name = "aside" }, "item")
        );

        await database.ExecuteAsync("ALTER TABLE y.item RENAME CONSTRAINT aside_pkey TO item_pkey");

        await Assert.That(refused.SqlState).IsEqualTo(DuplicateTable);
        await Assert.That(await database.RowsAsync("SELECT id FROM y.item")).IsEquivalentTo(["1"]);
        await Assert.That(await database.RowsAsync("SELECT id FROM x.item")).IsEquivalentTo(["2"]);
    }

    private static string Tables(string first, string second) =>
        $"module app; @table(\"{first}\") entity First {{ id: Int @primary; }} "
        + $"@table(\"{second}\") entity Second {{ id: Int @primary; }}";

    private static string Module(string module, string schema) =>
        $"module {module} @schema(\"{schema}\"); entity Item {{ id: Int @primary; }}";
}
