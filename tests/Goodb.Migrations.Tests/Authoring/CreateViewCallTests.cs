using System;
using System.Linq;
using Goodb.Migrations.Authoring;
using Goodb.Migrations.Authoring.Files;
using Goodb.SourceGeneration.Migrations.Files;
using static Goodb.Migrations.Tests.Authoring.Schemas;

namespace Goodb.Migrations.Tests.Authoring;

/// <summary>What <c>create</c> writes of a <c>view</c> (099) that calls a function of the database (042).</summary>
public sealed class CreateViewCallTests
{
    private const string Magnitude = "function magnitude(value: Int): Int = \"abs\"\n";

    private const string Sized =
        "view Sized { from s in Sale select { s.id; n = magnitude(s.amount) } }\n";

    private const string Distinct = "function distinct(value: Int): Int = \"abs\"\n";

    private const string Counted =
        "view Counted { from s in Sale select { s.id; n = count(from t in Sale select distinct(t.amount)) } }\n";

    private const string CountedMore =
        "view Counted { from s in Sale select { s.id; s.amount; n = count(from t in Sale select distinct(t.amount)) } }\n";

    private const string Big = "view Big { from v in Counted select { v.amount } }\n";

    // The function is there with no view that calls it, which 'create' does not write.
    private const string Called =
        "create module sales\n"
        + "create function distinct(value: Int): Int = \"abs\"\n"
        + "create entity Sale { id: Int @primary; amount: Int }\n";

    private const string External = "external view Counted { id: Int; n: Int }\n";

    [Test]
    [Arguments("")]
    [Arguments("@materialized ")]
    public async Task The_function_comes_before_the_view_that_calls_it(string annotation)
    {
        var schema = Sales(Magnitude, annotation + Sized);
        var text = Created([], schema);

        await Assert.That(Count(text, "create function magnitude")).IsEqualTo(1);

        await Assert
            .That(text.IndexOf("create function", StringComparison.Ordinal))
            .IsLessThan(text.IndexOf("view Sized", StringComparison.Ordinal));

        await Assert.That(Created([text], schema)).IsEmpty();
    }

    [Test]
    public async Task A_view_over_a_view_keeps_its_place()
    {
        var schema = Sales(
            Magnitude,
            "view Big { from v in Sized where magnitude(v.n) > 1 select { v.n } }\n",
            Sized
        );

        var text = Created([], schema);

        await Assert
            .That(text.IndexOf("view Sized", StringComparison.Ordinal))
            .IsBetween(0, text.IndexOf("view Big", StringComparison.Ordinal));

        await Assert.That(Created([text], schema)).IsEmpty();

        var without = Created([text], Sales(Magnitude));

        await Assert
            .That(without.IndexOf("drop view Big", StringComparison.Ordinal))
            .IsBetween(0, without.IndexOf("drop view Sized", StringComparison.Ordinal));
    }

    [Test]
    public async Task One_that_a_view_an_index_and_a_default_call_is_created_once_and_leaves_with_the_last()
    {
        const string zero = "function magnitude(value: Int): Int = \"abs\"\n";
        const string member = "size: Int @default(magnitude(1))";
        const string rule = "rules { index(magnitude(amount)) }";

        string Schema(string function, string size, string rules, string view) =>
            $"module sales\n{function}entity Sale {{ id: Int @primary; amount: Int; {size}; {rules} }}\n{view}";

        var all = Schema(zero, member, rule, Sized);
        var first = Created([], all);

        await Assert.That(Count(first, "create function magnitude")).IsEqualTo(1);
        await Assert.That(Created([first], all)).IsEmpty();

        var viewAlone = Schema(zero, "size: Int", "", Sized);
        var second = Created([first], viewAlone);
        await Assert.That(second).DoesNotContain("function");
        await Assert.That(Created([first, second], viewAlone)).IsEmpty();

        await Assert
            .That(() => Replayed(first, second, "module sales; drop function magnitude"))
            .Throws<InvalidOperationException>()
            .WithMessageContaining("The view 'Sized' still calls 'magnitude'");

        var none = Schema("", "size: Int", "", "");
        var third = Created([first, second], none);

        await Assert.That(third).Contains("drop view Sized");
        await Assert.That(third).Contains("which a view still calls");
        await Assert.That(third).Contains("// drop function magnitude");

        var dropped = third + "\ndrop function magnitude\n";
        await Assert.That(Created([first, second, dropped], none)).IsEmpty();
    }

    [Test]
    public async Task A_function_that_is_another_one_is_altered_and_the_view_is_not()
    {
        var first = Created([], Sales(Magnitude, Sized));
        var changed = Sales(Magnitude.Replace("abs", "sign", StringComparison.Ordinal), Sized);
        var second = Created([first], changed);

        await Assert.That(second).Contains("alter function magnitude");
        await Assert.That(second).DoesNotContain("view");
        await Assert.That(Created([first, second], changed)).IsEmpty();
    }

    // A view is held to the function at the end of the migration, so both are written.
    [Test]
    public async Task Another_signature_is_written_with_the_view_that_changes()
    {
        var first = Created([], Sales(Magnitude, Sized));

        var changed = Sales(
            "function magnitude(value: Int, least: Int): Int = \"max\"\n",
            Sized.Replace("s.amount)", "s.amount, 0)", StringComparison.Ordinal)
        );

        var second = Created([first], changed);

        await Assert.That(second).Contains("\nalter function magnitude");
        await Assert.That(second).Contains("alter view Sized");
        await Assert.That(Created([first, second], changed)).IsEmpty();
    }

    [Test]
    public async Task A_function_moves_to_another_module_with_the_view_that_calls_it()
    {
        var first = Created([], Sales(Magnitude, Sized));

        string[] changed =
        [
            "module base\n" + Magnitude,
            Sales(Sized.Replace("magnitude(", "base.magnitude(", StringComparison.Ordinal)),
        ];

        var second = Created([first], changed);

        await Assert.That(second).Contains("alter view Sized");
        await Assert.That(second).Contains("\ndrop function magnitude");
        await Assert.That(Created([first, second], changed)).IsEmpty();
    }

    // The module holds nothing but the function, and leaves with the view.
    [Test]
    public async Task The_module_of_the_function_leaves_with_the_view()
    {
        string[] schema =
        [
            "module base\n" + Magnitude + "entity Kept { id: Int @primary }\n",
            Sales(Sized.Replace("magnitude(", "base.magnitude(", StringComparison.Ordinal)),
        ];

        var first = Created([], schema);
        var second = Created([first], Sales());

        await Assert.That(second).Contains("drop view Sized");
        await Assert.That(second).Contains("\nkeep module base");
        await Assert.That(Created([first, second], Sales())).IsEmpty();
    }

    // While a table waits for a decision so do the views, and what they call stays as they call it.
    [Test]
    public async Task What_a_view_calls_stays_while_the_view_waits()
    {
        string Schema(string function, string call, string more) =>
            Sales($"view Sized {{ from s in Sale select {{ n = {call} }} }}\n", more, function);

        const string wide = "function magnitude(value: Int, least: Int): Int = \"max\"\n";
        const string taken = "@table(\"old\") entity Fresh { id: Int @primary }\n";
        const string former = "create entity sales.Old { id: Int @primary }\nkeep entity sales.Old";
        const string own = "module base\n" + Magnitude + "entity Kept { id: Int @primary }\n";

        var first = Created([], Schema(Magnitude, "magnitude(s.amount)", ""));
        var altered = Created([first, former], Schema(wide, "magnitude(s.amount, 0)", taken));

        await Assert.That(altered).Contains("A view calls 'magnitude'");
        await Assert.That(altered).DoesNotContain("\nalter function");

        var ofBase = Created([], own, Schema("", "base.magnitude(s.amount)", ""));
        var left = Created([ofBase, former], Schema("", "s.amount", taken));

        await Assert.That(left).Contains("A view that stays calls a function of this module.");
        await Assert.That(left).DoesNotContain("\nkeep module base");
    }

    // It is dropped at the top of the file, so that it waits for nothing.
    [Test]
    public async Task What_only_a_dropped_view_calls_is_altered_while_others_wait()
    {
        const string former = "create entity sales.Old { id: Int @primary }\nkeep entity sales.Old";
        const string taken = "@table(\"old\") entity Fresh { id: Int @primary }\n";

        var first = Created([], Sales(Magnitude, Sized));
        var wide = "function magnitude(value: Int, least: Int): Int = \"max\"\n";

        var second = Created([first, former], Sales(wide, taken));

        await Assert.That(second).Contains("drop view Sized");
        await Assert.That(second).Contains("\nalter function magnitude");
    }

    [Test]
    public async Task Distinct_is_the_call_as_in_the_build()
    {
        var called = Sales(Distinct, Counted);
        var first = Created([], called);

        await Assert.That(first).Contains("create function distinct");
        await Assert.That(Created([first], called)).IsEmpty();
    }

    // The text is the same, and says something else since the function is there.
    [Test]
    public async Task A_view_whose_distinct_becomes_a_call_is_altered()
    {
        var first = Created([], Sales(Counted));
        var second = Created([first], Sales(Distinct, Counted));

        await Assert.That(second).Contains("create function distinct");
        await Assert.That(second).Contains("alter view Counted");
        await Assert.That(Created([first, second], Sales(Distinct, Counted))).IsEmpty();
    }

    // A replay reads the view with the function until that is dropped, so that no file says what the schema says.
    [Test]
    public async Task A_view_whose_distinct_is_a_call_no_more_is_refused()
    {
        var first = Created([], Sales(Distinct, Counted));

        await Refused(first, Sales(Counted), "Counted");
    }

    [Test]
    public async Task A_new_view_that_would_call_the_former_function_is_refused() =>
        await Refused(Called, Sales(Counted), "Counted");

    [Test]
    public async Task An_external_view_that_would_call_the_former_function_is_refused() =>
        await Refused(Called + External, Sales(Counted), "Counted");

    [Test]
    public async Task A_view_under_another_is_refused_alone()
    {
        var first = Created([], Sales(Distinct, Counted));

        await Refused(first, Sales(CountedMore, Big), "Counted");
    }

    [Test]
    public async Task Each_view_that_would_call_the_former_function_is_refused() =>
        await Refused(
            Called,
            Sales(Counted, Counted.Replace("view Counted", "view Again", StringComparison.Ordinal)),
            "Again",
            "Counted"
        );

    // The way that the message names, which keeps what the database holds of a view that it has.
    [Test]
    public async Task A_view_that_selects_distinct_without_parentheses_is_altered()
    {
        var first = Created([], Sales(Distinct, Counted));
        var changed = Sales(Unwrapped(Counted));
        var second = Created([first], changed);

        await Assert.That(second).Contains("\nalter view Counted");
        await Assert.That(second).DoesNotContain("todo");
        await Assert.That(second).DoesNotContain("drop view");
        await Assert.That(second).Contains("// drop function distinct");

        var dropped = second + "\ndrop function distinct\n";
        await Assert.That(Created([first, dropped], changed)).IsEmpty();
    }

    // Without the parentheses each would be another value, or none (#346).
    [Test]
    [Arguments("(t.amount + 1) * 2")]
    [Arguments("(-t.amount)")]
    [Arguments("(t.amount)")]
    public async Task A_view_that_names_the_value_before_distinct_is_altered(string value)
    {
        var written = Counted.Replace("(t.amount)", " " + value, StringComparison.Ordinal);
        var first = Created([], Sales(Distinct, written));
        await Refused(first, Sales(written), "Counted");

        var changed = Sales(Named(written, value));
        var second = Created([first], changed);

        await Assert.That(second).Contains("\nalter view Counted");
        await Assert.That(second).DoesNotContain("todo");

        var dropped = second + "\ndrop function distinct\n";
        await Assert.That(Created([first, dropped], changed)).IsEmpty();
    }

    // The migrations have distinct values where the function takes no such value, and the schema says the same without it.
    [Test]
    public async Task A_view_that_was_never_the_call_is_refused_only_when_it_changes()
    {
        const string ofText = "create function distinct(value: String): String = \"lower\"\n";

        var first =
            Called.Replace(
                "create function distinct(value: Int): Int = \"abs\"\n",
                ofText,
                StringComparison.Ordinal
            ) + $"create {Counted}";

        await Assert.That(Proposed(first, Sales(Counted)).Diagnostics).IsEmpty();

        // One that changes is refused, since what it says now may be the call.
        await Refused(
            first,
            Sales(Counted.Replace("count(", "1 + count(", StringComparison.Ordinal)),
            "Counted"
        );

        var second = Created([first], Sales(Counted));
        await Assert.That(second).DoesNotContain("view");

        var dropped = second + "\ndrop function distinct\n";
        await Assert.That(Created([first, dropped], Sales(Counted))).IsEmpty();
    }

    // The other way, for who keeps the schema as it is.
    [Test]
    public async Task A_file_by_hand_makes_the_view_again_without_the_function()
    {
        var schema = Sales(Counted);
        var first = Created([], Sales(Distinct, Counted));

        var byHand = $"module sales\ndrop view Counted\ndrop function distinct\ncreate {Counted}";

        await Assert.That(Created([first, byHand], schema)).IsEmpty();
    }

    [Test]
    [Arguments("", "create view Counted")]
    [Arguments(External, "adopt view Counted")]
    public async Task One_that_the_migrations_did_not_make_is_declared_without_parentheses(
        string external,
        string statement
    )
    {
        var changed = Sales(Unwrapped(Counted));
        var second = Created([Called + external], changed);

        await Assert.That(second).Contains("\n" + statement);
        await Assert.That(second).DoesNotContain("todo");

        var dropped = second + "\ndrop function distinct\n";
        await Assert.That(Created([Called + external, dropped], changed)).IsEmpty();
    }

    // What is beside the view is written as ever, once nothing is refused.
    [Test]
    public async Task A_member_leaves_beside_the_view_that_has_no_parentheses_any_more()
    {
        const string noted = "view Noted { from s in Sale select { s.id; s.note } }\n";
        const string sale = "entity Sale { id: Int @primary; amount: Int; note: String }\n";

        var first = Created([], "module sales\n" + Distinct + Counted + noted + sale);

        string Schema(string counted) =>
            Sales(counted, noted.Replace("s.note", "s.amount", StringComparison.Ordinal));

        await Refused(first, Schema(Counted), "Counted");

        var changed = Schema(Unwrapped(Counted));
        var second = Created([first], changed);

        await Assert.That(second).Contains("keep note");
        await Assert.That(second).Contains("\nalter view Noted");

        var dropped = second + "\ndrop function distinct\n";
        await Assert.That(Created([first, dropped], changed)).IsEmpty();
    }

    private static string Named(string view, string value) =>
        view.Replace(
            $"select distinct {value}",
            $"let value = {value} select distinct value",
            StringComparison.Ordinal
        );

    private static string Unwrapped(string view) =>
        view.Replace("distinct(t.amount)", "distinct t.amount", StringComparison.Ordinal);

    private static async Task Refused(string migration, string schema, params string[] views)
    {
        var proposal = Proposed(migration, schema);
        var errors = proposal.Diagnostics.Where(x => x.IsError).OrderBy(x => x.Message).ToList();

        await Assert.That(proposal.File).IsNull();
        await Assert
            .That(errors.Select(x => x.Descriptor.Id))
            .IsEquivalentTo(views.Select(_ => "ORM688"));

        foreach (var (error, view) in errors.Zip(views))
        {
            await Assert
                .That(error.Message)
                .IsEqualTo(
                    $"View '{view}' has 'select distinct (…)', which the migrations may read as a call of 'function distinct', since they still have it and the schema no longer does: write it in the schema with a name that the value has before it, as 'let value = (…) select distinct value', or, where the parentheses hold all of it and it begins with a name, without them, as 'select distinct x', and run 'goodb migration create' again"
                );

            await Assert.That(error.Location?.FilePath).IsEqualTo("schema/f0.goql");
        }
    }

    // 'lower(' is of the language (105) wherever the module declares none, and each file of a module is read alone.
    [Test]
    [Arguments("")]
    [Arguments("@materialized ")]
    public async Task A_function_with_a_name_of_the_language_is_called_by_the_view(
        string annotation
    )
    {
        const string low =
            "view Low { from s in Shop select { s.id; n = lower(s.name); m = std.lower(s.name) } }\n";

        const string shop = "module sales\nentity Shop { id: Int @primary; name: String }\n";
        const string function = "module sales\nfunction lower(value: String): String = \"abs\"\n";

        var first = Created([], shop + annotation + low, function);

        await Assert.That(Count(first, "create function lower")).IsEqualTo(1);

        await Assert
            .That(first.IndexOf("create function", StringComparison.Ordinal))
            .IsLessThan(first.IndexOf("view Low", StringComparison.Ordinal));

        await Assert.That(Created([first], shop + annotation + low, function)).IsEmpty();

        await Assert
            .That(() => Replayed(first, "module sales; drop function lower"))
            .Throws<InvalidOperationException>()
            .WithMessageContaining("The view 'Low' still calls 'lower'");
    }

    [Test]
    public async Task A_view_that_calls_the_language_needs_no_function()
    {
        const string low = "view Low { from s in Shop select { s.id; n = lower(s.name) } }\n";
        const string shop = "module sales\nentity Shop { id: Int @primary; name: String }\n";

        var first = Created([], shop + low);

        await Assert.That(first).DoesNotContain("function");
        await Assert.That(Created([first], shop + low)).IsEmpty();
    }

    // The text is the same, and is the call of the function since that is there.
    [Test]
    public async Task A_view_whose_call_of_the_language_becomes_that_of_the_module_is_altered()
    {
        const string function = "function lower(value: String): String = \"abs\"\n";
        const string shop = "module sales\nentity Shop { id: Int @primary; name: String }\n";
        const string low = "view Low { from s in Shop select { s.id; n = lower(s.name) } }\n";

        var first = Created([], shop + low);
        var second = Created([first], shop + function + low);

        await Assert.That(second).Contains("create function lower");
        await Assert.That(second).Contains("alter view Low");
        await Assert.That(Created([first, second], shop + function + low)).IsEmpty();
    }

    // The language has the function too, so a schema may drop its own, and the text of the view stays.
    [Test]
    public async Task A_view_whose_call_becomes_that_of_the_language_is_refused_until_it_says_so()
    {
        const string function = "function lower(value: String): String = \"abs\"\n";
        const string shop = "module sales\nentity Shop { id: Int @primary; name: String }\n";
        const string low = "view Low { from s in Shop select { s.id; n = lower(s.name) } }\n";

        var first = Created([], shop + function + low);

        var proposal = MigrationProposal.Of(
            [
                new MigrationDirectoryFile("migrations/0001_init.goml", first),
                new MigrationDirectoryFile(
                    "migrations/migrations.lock",
                    $"goodb-migrations 1 naming=snake_case\ninit {MigrationHash.Of(first).Value} 1\n"
                ),
            ],
            new MigrationRequest(Sources(shop + low))
        );

        await Assert.That(proposal.File).IsNull();

        var error = proposal.Diagnostics.Single(x => x.IsError);

        await Assert.That(error.Descriptor.Id).IsEqualTo("ORM688");
        await Assert
            .That(error.Message)
            .IsEqualTo(
                "View 'Low' has 'lower(…)', which the migrations may read as a call of 'function lower', since they still have it and the schema no longer does: write it in the schema as 'std.lower(…)', and run 'goodb migration create' again"
            );

        var changed = shop + low.Replace("lower(", "std.lower(", StringComparison.Ordinal);
        var second = Created([first], changed);

        await Assert.That(second).Contains("\nalter view Low");
        await Assert.That(second).Contains("// drop function lower");

        var dropped = second + "\ndrop function lower\n";
        await Assert.That(Created([first, dropped], changed)).IsEmpty();
    }

    private static MigrationProposal Proposed(string migration, string schema) =>
        MigrationProposal.Of(
            [
                new MigrationDirectoryFile("migrations/0001_init.goml", migration),
                new MigrationDirectoryFile(
                    "migrations/migrations.lock",
                    $"goodb-migrations 1 naming=snake_case\ninit {MigrationHash.Of(migration).Value} 1\n"
                ),
            ],
            new MigrationRequest(Sources(schema))
        );

    private static int Count(string text, string part) =>
        text.Split(part, StringSplitOptions.None).Length - 1;

    private static string Sales(params string[] declarations) =>
        "module sales\n"
        + string.Concat(declarations)
        + "entity Sale { id: Int @primary; amount: Int }\n";
}
