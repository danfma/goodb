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
}
