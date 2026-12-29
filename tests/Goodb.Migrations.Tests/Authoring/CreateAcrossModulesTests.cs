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

        await Assert.That(text).Contains("rename old to other;");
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

    // A migration may write the module of the entity itself, and that is no other target.
    [Test]
    public async Task A_kept_entity_comes_back_whichever_way_its_reference_was_written()
    {
        var text = Created(
            [
                "create module m; create entity Person { id: Int @primary; } "
                    + "create entity Item { id: Int @primary; owner: m.Person?; }",
                "module m; keep entity Item;",
            ],
            $"module {of}; entity Person {{ id: Uuid @primary; }}",
            "module m; entity Person { id: Int @primary; } entity Item { id: Int @primary; owner: Person?; }"
        );

        await Assert.That(text).Contains("restore entity Item;");
        await Assert.That(text).DoesNotContain("declare");
        await Assert.That(text).DoesNotContain("todo");
    }

    // What an entity of another module reads is a value of that module.
    [Test]
    public async Task A_session_value_is_read_in_its_own_module_alone()
    {
        const string read =
            "entity Item { id: Int @primary; tenant: Int; rules { postgres::policy(tenant == session::tenant); } }";

        var before = Created(
            [],
            $"module {of}; session tenant: Int; entity Person {{ id: Int @primary; }}",
            $"module m; session tenant: Int; {read}"
        );

        var text = Created(
            [before],
            $"module {of}; session tenant: Long; entity Person {{ id: Int @primary; }}",
            $"module m; session tenant: Int; {read}"
        );

        await Assert.That(text).Contains("\nalter session tenant: Long;");
    }

    [Test]
    public async Task A_function_is_called_in_its_own_module_alone()
    {
        const string called = "entity Item { id: Int @primary; code: String @default(next()); }";

        var text = Created(
            [
                $"create module {of}; create function next(): String = \"next\"; "
                    + "create entity Person { id: Int @primary; } "
                    + "create module m; create function next(): String = \"next\"; create "
                    + called,
            ],
            $"module {of}; function next(): Int = \"next\"; entity Person {{ id: Int @primary; }}",
            $"module m; function next(): String = \"next\"; {called}"
        );

        await Assert.That(text).Contains("\nalter function next(): Int = \"next\";");
    }

    // 049, 055: a record in another file referring to composite-key entities of its module and another module
    // builds cleanly for 'create' and leaves no drift on replay.
    [Test]
    public async Task A_record_referring_to_entities_of_other_files_creates_and_replays_cleanly()
    {
        var remote =
            $"module {of}; entity Venue {{ t: Int; id: Int; rules {{ primary(t, id); }} }}";
        var local = "module m; entity Room { t: Int; id: Int; rules { primary(t, id); } }";
        var records = $"module m; record Booking {{ room: Room; venue: {of}.Venue?; }}";

        var created = Created([], remote, local, records);

        await Assert.That(created).Contains($"create module {of};");
        await Assert.That(created).Contains("create entity Venue {");
        await Assert.That(created).Contains("create entity Room {");
        await Assert.That(created).Contains("primary(t, id);");

        // Replaying the created migration against the same three files produces no further changes.
        var after = Created([created], remote, local, records);

        await Assert.That(after).IsEqualTo(string.Empty);
    }
}
