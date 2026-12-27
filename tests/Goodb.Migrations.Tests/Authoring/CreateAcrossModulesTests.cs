using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Migrations.Tests.Authoring.Schemas;

namespace Goodb.Migrations.Tests.Authoring;

/// <summary>
/// 049: what <c>create</c> writes where a reference goes to an entity of another module, as <see cref="CreateTests"/>
/// has it inside of one. The module of the target comes before that of the reference and after it.
/// </summary>
[Arguments("a")]
[Arguments("z")]
public sealed class CreateAcrossModulesTests(string of)
{
    private const string Item = "entity Item { id: Int @primary; }";

    private string Person => $"module {of}; entity Person {{ id: Int @primary; }}";

    private string ItemOfPerson =>
        $"module m; entity Item {{ id: Int @primary; owner: {of}.Person?; }}";

    private string Both =>
        $"create module {of}; create entity Person {{ id: Int @primary; }} "
        + $"create module m; create entity Item {{ id: Int @primary; owner: {of}.Person?; }}";

    [Test]
    public async Task A_kept_entity_comes_back_with_its_reference()
    {
        var text = Created([Both, "module m; keep entity Item;"], Person, ItemOfPerson);

        await Assert.That(text).Contains("restore entity Item;");
        await Assert.That(text).DoesNotContain("declare");
    }

    [Test]
    public async Task A_kept_reference_comes_back()
    {
        var text = Created(
            [Both, "module m; alter entity Item { keep owner; }"],
            Person,
            ItemOfPerson
        );

        await Assert.That(text).Contains("restore owner");
        await Assert.That(text).DoesNotContain("declare");
    }

    [Test]
    public async Task An_entity_is_kept_before_the_one_it_refers_to()
    {
        var text = Created([Both], $"module {of};", "module m;");

        var referrer = text.IndexOf("keep entity Item;", StringComparison.Ordinal);
        var referred = text.IndexOf("keep entity Person;", StringComparison.Ordinal);

        await Assert.That(referrer).IsGreaterThanOrEqualTo(0);
        await Assert.That(referred).IsGreaterThan(referrer);
    }

    [Test]
    public async Task What_a_blocked_entity_refers_to_is_not_kept()
    {
        var text = Created(
            [Both.Replace("owner:", "old: String?; owner:")],
            $"module {of};",
            "module m; entity Item { id: Int @primary; other: String? @column(\"old\"); }"
        );

        await Assert.That(text).DoesNotContain("\nkeep entity Person;");
    }

    [Test]
    public async Task A_kept_reference_to_a_dropped_entity_is_todo()
    {
        var text = Created(
            [Both, $"module m; keep entity Item; module {of}; drop entity Person;"],
            $"module {of};",
            $"module m; {Item}"
        );

        await Assert.That(text).Contains("referred to a Person that was dropped");
        await Assert.That(text).DoesNotContain("restore entity Item;");
    }

    // The column holds keys of rows that are gone, which no 'restore' gives to another entity of the name.
    [Test]
    public async Task A_column_kept_of_a_reference_to_a_dropped_entity_has_to_go_first()
    {
        var text = Created(
            [
                Both,
                $"module m; alter entity Item {{ keep owner; }} module {of}; drop entity Person; create entity Person {{ id: Int @primary; }}",
            ],
            Person,
            ItemOfPerson
        );

        await Assert.That(text).Contains("referred to a Person that was dropped");
        await Assert.That(text).DoesNotContain("restore owner");
    }

    [Test]
    public async Task A_kept_reference_to_an_entity_that_loses_its_key_is_todo()
    {
        var text = Created(
            [Both, "module m; keep entity Item;"],
            $"module {of}; entity Person {{ id: Int; }}",
            $"module m; {Item}"
        );

        await Assert.That(text).Contains("which has no key that it could hold: its column");
        await Assert.That(text).DoesNotContain("restore entity Item;");
    }

    [Test]
    public async Task A_key_that_a_blocked_entity_refers_to_waits_for_it()
    {
        var text = Created(
            [Both.Replace("owner:", "old: String?; owner:")],
            $"module {of}; entity Person {{ id: Uuid @primary; }}",
            ItemOfPerson.Replace("owner:", "other: String? @column(\"old\"); owner:")
        );

        await Assert.That(text).Contains("The key of `Person` waits for `Item`");
    }

    // An entity of the module with the name of the target is another one, so its rows are for a person to look at.
    [Test]
    public async Task A_kept_reference_to_another_entity_of_that_name_is_todo()
    {
        var text = Created(
            [Both, "module m; alter entity Item { keep owner; }"],
            Person,
            "module m; entity Person { id: Int @primary; } entity Item { id: Int @primary; owner: Person?; }"
        );

        await Assert.That(text).Contains("restore owner: Person?;");
        await Assert.That(text).Contains("todo;");
    }
}
