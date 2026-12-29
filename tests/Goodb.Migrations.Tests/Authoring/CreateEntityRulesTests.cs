using System.Collections.Generic;
using System.Linq;
using Goodb.Abstractions.Migrations;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Planning;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Migrations.Tests.Authoring.Schemas;

namespace Goodb.Migrations.Tests.Authoring;

/// <summary>085: <c>create</c> and replay for entity <c>rules</c> blocks, including inherited checks on altered members.</summary>
public sealed class CreateEntityRulesTests
{
    [Test]
    public async Task Altering_an_inherited_member_with_an_entity_check_does_not_duplicate_the_check()
    {
        const string firstSchema = """
            module shop;
            trait Priced { price: Int; }
            entity Item extending Priced {
              id: Int @primary;
              rules {
                check(price > 0, name: "pos");
              }
            }
            """;

        const string secondSchema = """
            module shop;
            trait Priced { price: Long; }
            entity Item extending Priced {
              id: Int @primary;
              rules {
                check(price > 0, name: "pos");
              }
            }
            """;

        const string thirdSchema = """
            module shop;
            trait Priced { price: Long?; }
            entity Item extending Priced {
              id: Int @primary;
              rules {
                check(price > 0, name: "pos");
              }
            }
            """;

        var first = Created([], firstSchema);

        await Assert.That(first).Contains("price: Int @check(price > 0, name: \"pos\");");
        await Assert.That(Created([first], firstSchema)).DoesNotContain("entity");

        var second = Created([first], secondSchema);

        await Assert.That(second).Contains("alter price: Long;");
        await Assert.That(second).DoesNotContain("@check(price > 0, name: \"pos\")");
        await Assert.That(second).Contains("add check(price > 0, name: \"pos\");");
        await Assert.That(Created([first, second], secondSchema)).DoesNotContain("entity");

        var third = Created([first, second], thirdSchema);

        await Assert.That(third).Contains("alter price: Long?;");
        await Assert.That(third).DoesNotContain("pos");
        await Assert.That(Created([first, second, third], thirdSchema)).DoesNotContain("entity");
    }

    [Test]
    public async Task Alter_entity_can_add_members_named_after_contextual_rule_words()
    {
        const string firstSchema = "module shop;\nentity Doc { id: Int @primary; }\n";

        const string secondSchema = """
            module shop;
            entity Doc {
              id: Int @primary;
              index: Int @default(0);
              unique: Bool @default(false);
              check: String @default("");
              primary: Int @default(0);
              policy: String @default("");
              rules: String @default("");
            }
            """;

        var first = Created([], firstSchema);
        var second = Created([first], secondSchema);

        await Assert.That(second).Contains("add index: Int @default(0);");
        await Assert.That(second).Contains("add unique: Bool @default(false);");
        await Assert.That(second).Contains("add check: String @default(\"\");");
        await Assert.That(second).Contains("add primary: Int @default(0);");
        await Assert.That(second).Contains("add policy: String @default(\"\");");
        await Assert.That(second).Contains("add rules: String @default(\"\");");
        await Assert.That(Created([first, second], secondSchema)).DoesNotContain("entity");
    }

    [Test]
    public async Task Unnamed_check_over_inherited_member_keeps_entity_check_name_in_create_and_adopt()
    {
        const string schema = """
            module shop;
            trait Priced { price: Int; }
            entity Item extending Priced {
              id: Int @primary;
              rules {
                check(price > 0);
              }
            }
            @table("goods")
            entity Parcel extending Priced {
              id: Int @primary;
              rules {
                check(price > 0);
              }
            }
            """;

        var first = Created([], schema);

        await Assert.That(first).Contains("check(price > 0);");
        await Assert.That(first).DoesNotContain("@check(price > 0)");
        await Assert.That(Created([first], schema)).DoesNotContain("entity");

        // Schema and replayed migration produce the exact same constraint names.
        var parsedSchema = SchemaReader.Read(
            "schema/shop.goql",
            schema,
            NamingConvention.SnakeCase
        );

        var schemaTables = DatabaseLowering
            .Lower([parsedSchema], NamingConvention.SnakeCase)
            .Tables;

        var replayedTables = DatabaseLowering
            .Lower(Replayed(first).Modules, NamingConvention.SnakeCase)
            .Tables;

        await Assert
            .That(
                schemaTables
                    .Single(x => x.Table.Name == "item")
                    .TableConstraints!.Single(x => x.Kind == ConstraintIrKind.Check)
                    .Name
            )
            .IsEqualTo("item_check");

        await Assert
            .That(
                replayedTables
                    .Single(x => x.Table.Name == "item")
                    .TableConstraints!.Single(x => x.Kind == ConstraintIrKind.Check)
                    .Name
            )
            .IsEqualTo("item_check");

        await Assert
            .That(
                schemaTables
                    .Single(x => x.Table.Name == "goods")
                    .TableConstraints!.Single(x => x.Kind == ConstraintIrKind.Check)
                    .Name
            )
            .IsEqualTo("goods_check");

        await Assert
            .That(
                replayedTables
                    .Single(x => x.Table.Name == "goods")
                    .TableConstraints!.Single(x => x.Kind == ConstraintIrKind.Check)
                    .Name
            )
            .IsEqualTo("goods_check");

        // External entity with inherited unnamed check keeps the entity check in rules with one name.
        const string externalSchema = """
            module shop;
            trait Priced { price: Int; }
            external entity CatalogItem extending Priced {
              id: Int @primary;
              rules {
                check(price > 0);
              }
            }
            """;

        var firstExternal = Created([], externalSchema);

        await Assert.That(firstExternal).Contains("check(price > 0);");
        await Assert.That(firstExternal).DoesNotContain("@check(price > 0)");
        await Assert.That(Created([firstExternal], externalSchema)).DoesNotContain("entity");

        // Adopt (existing external entity becoming owned) leaves the unnamed check in rules too.
        const string adoptedSchema = """
            module shop;
            trait Priced { price: Int; }
            entity CatalogItem extending Priced {
              id: Int @primary;
              rules {
                check(price > 0);
              }
            }
            """;

        var adopted = Created([firstExternal], adoptedSchema);

        await Assert.That(adopted).Contains("check(price > 0);");
        await Assert.That(adopted).DoesNotContain("@check(price > 0)");

        await Assert
            .That(Created([firstExternal, adopted], adoptedSchema))
            .DoesNotContain("entity");

        // Verbatim naming convention preserves the verbatim table name in both schema and migration.
        var firstVerbatim = CreatedUnder([], schema, NamingConvention.Verbatim);

        await Assert.That(firstVerbatim).Contains("check(price > 0);");
        await Assert.That(firstVerbatim).DoesNotContain("@check(price > 0)");

        await Assert
            .That(CreatedUnder([firstVerbatim], schema, NamingConvention.Verbatim))
            .DoesNotContain("entity");

        var replayedVerbatim = DatabaseLowering
            .Lower(
                MigrationReplay
                    .Run(
                        [MigrationParser.Parse("migrations/0001_m1.goml", firstVerbatim)],
                        NamingConvention.Verbatim
                    )
                    .Final.Modules,
                NamingConvention.Verbatim
            )
            .Tables;

        await Assert
            .That(
                replayedVerbatim
                    .Single(x => x.Table.Name == "Item")
                    .TableConstraints!.Single(x => x.Kind == ConstraintIrKind.Check)
                    .Name
            )
            .IsEqualTo("Item_check");
    }

    private static string CreatedUnder(
        IEnumerable<string> migrations,
        string schema,
        NamingConvention convention
    )
    {
        var project = DeclaredSchema.Read(
            [new SchemaSource("schema/f0.goql", schema, NamingConventions.Written(convention))],
            convention
        );

        var parsed = migrations
            .Select((x, i) => MigrationParser.Parse($"migrations/{i + 1:D4}_m{i + 1}.goml", x))
            .ToList();

        var given = MigrationReplay.Run(parsed, convention).Final;

        return ClosedPlan
            .Of(
                parsed,
                given,
                SchemaShape.Of(project.Modules, convention),
                convention,
                project.Extensions
            )
            .Text;
    }
}
