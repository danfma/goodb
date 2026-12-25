using System.Linq;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests;

public sealed class DatabaseLoweringTests
{
    [Test]
    public async Task Lowers_every_module_and_names_the_entity_of_each_table()
    {
        var database = LoweredSchemas.Lower(
            "module shop; entity Order { @primary id: Int; } entity Line { @primary id: Int; }",
            "module stock; entity Box { @primary id: Int; }",
            "module shop; entity Buyer { @primary id: Int; }"
        );

        await Assert
            .That(string.Join(",", database.Tables.Select(x => x.Entity)))
            .IsEqualTo("shop.Order,shop.Line,stock.Box,shop.Buyer");

        await Assert
            .That(string.Join(",", database.Schemas.Select(x => x.Schema)))
            .IsEqualTo("shop,stock");
    }

    [Test]
    public async Task Gives_no_table_to_an_abstract_entity()
    {
        var database = LoweredSchemas.Lower(
            "module app; abstract entity Audited { at: DateTime; } entity Note extending Audited { @primary id: Int; }"
        );

        await Assert
            .That(string.Join(",", database.Tables.Select(x => x.Entity)))
            .IsEqualTo("app.Note");

        await Assert
            .That(string.Join(",", database.Tables[0].Columns.Select(x => x.Name)))
            .IsEqualTo("at,id");
    }

    [Test]
    public async Task Takes_the_database_schema_that_is_written()
    {
        var database = LoweredSchemas.Lower(
            """@schema("public") module sales; entity Order { @primary id: Int; } @table("t", schema: "shop") entity Line { @primary id: Int; }"""
        );

        await Assert
            .That(string.Join(",", database.Schemas.Select(x => x.Schema)))
            .IsEqualTo("public,shop");
    }

    [Test]
    public async Task Gives_nothing_for_no_module()
    {
        var database = LoweredSchemas.Lower();

        await Assert.That(database.Schemas).IsEmpty();
        await Assert.That(database.Tables).IsEmpty();
    }
}
