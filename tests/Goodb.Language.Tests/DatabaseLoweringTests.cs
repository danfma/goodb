using System;
using System.Linq;
using System.Threading.Tasks;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;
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
            "module shop; entity Order { id: Int @primary; } entity Line { id: Int @primary; }",
            "module stock; entity Box { id: Int @primary; }",
            "module shop; entity Buyer { id: Int @primary; }"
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
            "module app; abstract entity Audited { at: DateTime; } entity Note extending Audited { id: Int @primary; }"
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
            """module sales @schema("public"); entity Order { id: Int @primary; } @table("t", schema: "shop") entity Line { id: Int @primary; }"""
        );

        await Assert
            .That(string.Join(",", database.Schemas.Select(x => x.Schema)))
            .IsEqualTo("public,shop");
    }

    [Test]
    public async Task Reads_an_escaped_quote_in_every_database_name()
    {
        var database = LoweredSchemas.Lower(
            """module sales @schema("s\"1"); @table("t\"2") @unique(a, name: "u\"3") entity Order { id: Int @primary; a: Int @column("c\"4"); } @table("l", schema: "s\"5") entity Line { id: Int @primary; }"""
        );

        var order = database.Tables[0];

        await Assert.That(order.Table.Schema).IsEqualTo("s\"1");
        await Assert.That(order.Table.Name).IsEqualTo("t\"2");
        await Assert.That(order.TableConstraints!.Single().Name).IsEqualTo("u\"3");
        await Assert.That(order.Columns[1].Name).IsEqualTo("c\"4");
        await Assert.That(database.Tables[1].Table.Schema).IsEqualTo("s\"5");
    }

    // What the replay of migrations builds: the schema is said once, by the module.
    [Test]
    public async Task Takes_the_schema_of_the_module_for_an_entity_that_names_none()
    {
        var read = LoweredSchemas.Read(
            "module sales; entity Order { id: Int @primary; buyer: Buyer; } entity Buyer { id: Int @primary; }"
        );

        var database = DatabaseLowering.Lower(
            [read with { ModuleSchema = "public" }],
            NamingConvention.SnakeCase
        );

        await Assert.That(database.Schemas.Single().Schema).IsEqualTo("public");
        await Assert.That(database.Tables.All(x => x.Table.Schema == "public")).IsTrue();
        await Assert
            .That(database.Tables[0].ForeignKeys!.Single().References.Schema)
            .IsEqualTo("public");
    }

    [Test]
    [Arguments("Order", "'Order.buyer' refers to 'Buyer', which has no table in its module.")]
    [Arguments(
        "Order,Keyless",
        "'Order.buyer' refers to 'Buyer', which has no key that it can hold."
    )]
    public async Task Refuses_a_model_that_lacks_what_a_reference_reaches(
        string entities,
        string message
    )
    {
        var read = LoweredSchemas.Read(
            "module sales; entity Order { id: Int @primary; buyer: Buyer; } entity Buyer { id: Int @primary; }"
        );

        var order = read.Entities[0];
        var keyless = read.Entities[1] with { Properties = default };
        EntityModel[] kept = entities == "Order" ? [order] : [order, keyless];
        var incomplete = read with { Entities = new EquatableArray<EntityModel>(kept) };

        await Assert
            .That(() => DatabaseLowering.Lower([incomplete], NamingConvention.SnakeCase))
            .Throws<InvalidOperationException>()
            .WithMessage(message);
    }

    [Test]
    public async Task Refuses_a_constraint_over_a_member_that_is_not_there()
    {
        var read = LoweredSchemas.Read(
            "module sales; @unique(a, b) entity Order { id: Int @primary; a: Int; b: Int; }"
        );

        var order = read.Entities[0];

        var incomplete = order with
        {
            Properties = new EquatableArray<PropertyModel>([.. order.Properties.Take(2)]),
        };

        await Assert
            .That(() =>
                DatabaseLowering.Lower(
                    [read with { Entities = new EquatableArray<EntityModel>([incomplete]) }],
                    NamingConvention.SnakeCase
                )
            )
            .Throws<InvalidOperationException>()
            .WithMessage("A constraint of 'Order' names 'b', which is no member with a column.");
    }

    [Test]
    public async Task Gives_nothing_for_no_module()
    {
        var database = LoweredSchemas.Lower();

        await Assert.That(database.Schemas).IsEmpty();
        await Assert.That(database.Tables).IsEmpty();
    }
}
