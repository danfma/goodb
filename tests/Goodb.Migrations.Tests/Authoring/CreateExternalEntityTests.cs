using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Migrations.Tests.Authoring.Schemas;

namespace Goodb.Migrations.Tests.Authoring;

/// <summary>049: what <c>create</c> writes of an external entity, and how the language replays it.</summary>
public sealed class CreateExternalEntityTests
{
    private const string Platform = "module platform;\n";
    private const string Id = "id: Int @primary;";

    private const string External =
        Platform + "external entity Operator { " + Id + " name: String; }";

    private const string Managed = Platform + "entity Operator { " + Id + " name: String; }";

    [Test]
    public async Task A_new_external_entity_is_declared_and_nothing_is_created_for_it()
    {
        var text = Created([], External);

        await Assert.That(text).Contains("external entity Operator {");
        await Assert.That(text).DoesNotContain("create entity");
        await Assert.That(Created([text], External)).DoesNotContain("entity");
    }

    [Test]
    public async Task A_changed_external_entity_is_declared_whole_again()
    {
        var first = Created([], External);
        var changed = Platform + "external entity Operator { " + Id + " title: String; }";

        var second = Created([first], changed);

        await Assert.That(second).Contains("external entity Operator {");
        await Assert.That(second).Contains("title: String;");
        await Assert.That(second).DoesNotContain("alter entity");
        await Assert.That(Created([first, second], changed)).DoesNotContain("entity");
    }

    [Test]
    public async Task An_entity_that_becomes_external_is_not_dropped()
    {
        var first = Created([], Managed);

        var second = Created([first], External);

        await Assert.That(second).Contains("external entity Operator {");
        await Assert.That(second).DoesNotContain("drop");
        await Assert.That(second).DoesNotContain("keep");
        await Assert.That(Created([first, second], External)).DoesNotContain("entity");
    }

    [Test]
    public async Task A_kept_entity_that_comes_back_as_external_is_declared_and_not_restored()
    {
        var first = Created([], Managed);
        const string kept = "module platform;\nkeep entity Operator;\n";

        var third = Created([first, kept], External);

        await Assert.That(third).DoesNotContain("restore");
        await Assert.That(third).Contains("external entity Operator {");
        await Assert.That(Created([first, kept, third], External)).DoesNotContain("entity");
    }

    [Test]
    public async Task An_external_entity_that_becomes_managed_is_adopted()
    {
        var first = Created([], External);

        var second = Created([first], Managed);

        await Assert.That(second).Contains("adopt entity Operator {");
        await Assert.That(second).DoesNotContain("create entity");
        await Assert.That(Created([first, second], Managed)).DoesNotContain("entity");
    }

    [Test]
    public async Task An_external_entity_that_left_is_forgotten()
    {
        var first = Created([], External + "\nentity Kept { id: Int @primary; }");
        var left = Platform + "entity Kept { id: Int @primary; }";

        var second = Created([first], left);

        await Assert.That(second).Contains("drop entity Operator;");
        await Assert.That(second).DoesNotContain("keep entity");
        await Assert.That(Created([first, second], left)).DoesNotContain("Operator");
    }

    [Test]
    public async Task A_constraint_name_of_an_external_table_is_not_taken_from_this_project()
    {
        var schema =
            Platform
            + "@unique(name, name: \"by_name\") external entity Operator { "
            + Id
            + " name: String; }\n@unique(name, name: \"by_name\") entity Kept { id: Int @primary; name: String; }";

        var first = Created([], schema);

        await Assert.That(Created([first], schema)).DoesNotContain("entity");
    }

    // 066: the call of a default is held to its function when the entity is read, so the function comes before.
    [Test]
    public async Task A_default_that_a_function_gives_is_declared_after_the_function()
    {
        var schema =
            Platform
            + "function today(): Date = \"public.today\";\n"
            + "external entity Operator { "
            + Id
            + " at: Date @default(today()); }";

        var text = Created([], schema);

        await Assert
            .That(text.IndexOf("create function today", StringComparison.Ordinal))
            .IsBetween(0, text.IndexOf("external entity Operator", StringComparison.Ordinal));

        await Assert.That(text).Contains("@default(today())");
        await Assert.That(Created([text], schema)).DoesNotContain("entity");
        await Assert.That(Created([text], schema)).DoesNotContain("function");
    }
}
