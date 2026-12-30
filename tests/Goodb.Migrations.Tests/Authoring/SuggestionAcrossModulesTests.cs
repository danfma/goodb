using System;
using System.Linq;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Migrations.Tests.Authoring.Schemas;

namespace Goodb.Migrations.Tests.Authoring;

/// <summary>
/// 049: what <c>create</c> suggests about an entity that goes to another module works as it is written, in the place of
/// its <c>todo;</c>.
/// </summary>
public sealed class SuggestionAcrossModulesTests
{
    private const string Keep = "entity Keep { id: Int @primary }";
    private const string Visit = "entity Visit { id: Int @primary }";
    private const string A = "module a @schema(\"public\"); ";
    private const string B = "module b @schema(\"public\"); ";

    private const string Both =
        "create module a @schema(\"public\"); create " + Keep + "; create " + Visit;

    private const string InB =
        "create module b @schema(\"public\"); rename entity a.Visit to b.Visit";

    [Test]
    public async Task An_entity_that_leaves_its_module_is_named_with_the_one_it_goes_to()
    {
        var text = Created([Both], A + Keep, B + Visit);

        await Assert.That(text).Contains("// rename entity a.Visit to b.Visit");
        await NothingIsLeft([Both], A + Keep, B + Visit);
    }

    [Test]
    public async Task An_entity_that_stays_in_its_module_is_named_alone()
    {
        const string renamed = "@table(\"visit\") entity Meeting { id: Int @primary }";

        var text = Created([Both], A + Keep + renamed);

        await Assert.That(text).Contains("// rename entity Visit to Meeting");
        await NothingIsLeft([Both], A + Keep + renamed);
    }

    [Test]
    public async Task An_entity_that_goes_back_is_named_with_its_first_module() =>
        await NothingIsLeft([Both, InB], A + Keep + Visit, B + "entity Other { id: Int @primary }");

    [Test]
    public async Task An_entity_takes_another_name_and_another_module() =>
        await NothingIsLeft(
            [Both],
            A + Keep,
            B + "@table(\"visit\") entity Meeting { id: Int @primary }"
        );

    // Each entity of it is suggested by itself, whichever refers to the other.
    [Test]
    [Arguments("entity Keep { id: Int @primary; visit: Visit } entity Visit { id: Int @primary }")]
    [Arguments("entity Keep { id: Int @primary } entity Visit { id: Int @primary; keep: Keep }")]
    [Arguments(
        "entity Keep { id: Int @primary; visit: Visit? } entity Visit { id: Int @primary; keep: Keep? }"
    )]
    public async Task A_module_that_takes_another_name_takes_its_entities(string entities)
    {
        var made =
            "create module a @schema(\"public\"); "
            + entities
                .Replace("} entity", "}; create entity", StringComparison.Ordinal)
                .Replace("entity Keep", "create entity Keep", StringComparison.Ordinal);

        await NothingIsLeft([made], B + entities);
    }

    [Test]
    public async Task What_refers_to_an_entity_that_moves_goes_on_referring_to_it() =>
        await NothingIsLeft(
            [Both + "; create module m; create entity Order { id: Int @primary; visit: a.Visit }"],
            A + Keep,
            B + Visit,
            "module m; entity Order { id: Int @primary; visit: b.Visit }"
        );

    [Test]
    public async Task A_kept_entity_comes_back_and_goes_to_the_other_module() =>
        await NothingIsLeft([Both, "module a; keep entity Visit"], A + Keep, B + Visit);

    // Its module has to be there again before it is, and once for the two entities.
    [Test]
    public async Task A_kept_module_comes_back_for_the_entities_that_leave_it()
    {
        string[] kept = [Both, "module a; keep entity Visit; keep entity Keep; keep module a"];

        var text = Created(kept, B + Keep + Visit);

        await Assert.That(text.Split("// restore module a").Length - 1).IsEqualTo(1);
        await NothingIsLeft(kept, B + Keep + Visit);
    }

    [Test]
    public async Task A_kept_module_that_the_project_has_again_is_not_suggested()
    {
        string[] kept = [Both, "module a; keep entity Visit; keep entity Keep; keep module a"];

        var text = Created(kept, A + Keep, B + Visit);

        await Assert.That(text).Contains("\nrestore module a");
        await Assert.That(text).DoesNotContain("// restore module a");
        await NothingIsLeft(kept, A + Keep, B + Visit);
    }

    [Test]
    public async Task An_external_entity_goes_to_another_module() =>
        await NothingIsLeft(
            ["create module a @schema(\"public\"); create " + Keep + "; external " + Visit],
            A + Keep,
            B + "external " + Visit
        );

    [Test]
    public async Task A_policy_reads_the_session_value_of_the_module_it_goes_to() =>
        await NothingIsLeft(
            [
                "create module a @schema(\"public\"); create session t: Int; create "
                    + Keep
                    + "; create entity Visit { id: Int @primary; t: Int; rules { postgres::policy(t == session::t) } }",
            ],
            A + "session t: Int; " + Keep,
            B
                + "session t: Int; entity Visit { id: Int @primary; t: Int; rules { postgres::policy(t == session::t) } }"
        );

    // Written above the entity that goes, a 'drop' of what it reads would be refused.
    [Test]
    [Arguments(
        "session t: Int",
        "entity Visit { id: Int @primary; t: Int; rules { postgres::policy(t == session::t) } }",
        "drop session t",
        "module a; drop session t"
    )]
    public async Task What_an_entity_that_goes_still_reads_is_dropped_once_it_does_not(
        string declared,
        string visit,
        string drop,
        string later
    )
    {
        var made =
            $"create module a @schema(\"public\"); create {declared}; create {Keep}; create {visit}";

        var text = Created([made], A + Keep, B + declared + "; " + visit);
        var lines = text.Split('\n').ToList();
        var at = lines.IndexOf("// " + drop);

        await Assert.That(at).IsGreaterThan(0);
        await Assert.That(lines[at - 1]).IsEqualTo("// After the change that ends that, write:");

        // A file after this one may drop the value, as it says.
        await Assert.That(() => Replayed(made, TakenSuggestions.Of(text), later)).ThrowsNothing();
    }

    // The entity that still calls it has a change to come, so nothing is said of the function until it can go.
    [Test]
    public async Task What_a_blocked_entity_still_calls_is_dropped_by_the_create_after_it()
    {
        const string function = "function next(): String = \"next\"";
        const string visit = "entity Visit { id: Int @primary; t: String @default(next()) }";

        var made =
            $"create module a @schema(\"public\"); create {function}; create {Keep}; create {visit}";

        var asked = Created([made], A + Keep, B + function + "; " + visit);
        var taken = TakenSuggestions.Of(asked);
        var closing = Created([made, taken], A + Keep, B + function + "; " + visit);

        await Assert.That(asked).DoesNotContain("drop function");
        await Assert.That(closing).Contains("drop function next");

        await Assert
            .That(Created([made, taken, closing], A + Keep, B + function + "; " + visit))
            .IsEqualTo(string.Empty);
    }

    // The next 'create' has nothing to write but that a module without entities is kept.
    private static async Task NothingIsLeft(string[] migrations, params string[] project)
    {
        var taken = TakenSuggestions.Of(Created(migrations, project));
        var next = Created([.. migrations, taken], project);

        await Assert.That(taken).DoesNotContain("todo");

        await Assert.That(next.Split('\n').Where(x => x.Length > 0 && !IsKeptModule(x))).IsEmpty();
    }

    private static bool IsKeptModule(string line) =>
        line.StartsWith("keep module ", StringComparison.Ordinal);
}
