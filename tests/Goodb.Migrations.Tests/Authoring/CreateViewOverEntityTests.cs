using Goodb.Migrations.Authoring.Comparison;
using Goodb.SourceGeneration.Emit;

namespace Goodb.Migrations.Tests.Authoring;

/// <summary>308: what <c>create</c> writes of an entity whose name a <c>view</c> of the project has now.</summary>
public class CreateViewOverEntityTests
{
    private const string Sale = "module sales\n\nentity Sale { id: Int @primary; amount: Int }\n";

    private const string View =
        "view Revenue { from s in Sale select { s.id; total = s.amount } }\n";

    private const string BothViews =
        "view Customer { from s in Sale select { s.id } } view Invoice { from s in Sale select { s.id; s.amount } }";

    private const string Members = "entity Revenue { id: Int @primary; total: Int }\n";

    private const string Created = "create function magnitude(value: Int): Int = \"abs\"\n";

    private const string Wide = "function magnitude(value: Int, least: Int): Int = \"max\"\n";

    // A view over the name of an entity with a table, which waits for a person.
    private const string Taken = "view Revenue { from s in Sale select { s.id } }\n";

    private const string Widened =
        "view Sized { from s in Sale select { s.id; n = magnitude(s.amount, 0) } }\n";

    private static readonly string ExternalTodo = ExternalTodoWith("");

    // The last two have the name of the view on one of the databases.
    [Test]
    [Arguments("")]
    [Arguments("@table(\"revenue\") ")]
    [Arguments("@table(\"sales.revenue\") ")]
    public async Task An_external_entity_is_adopted_as_the_view_that_it_named(string table)
    {
        var first = Schemas.Created([], Sale + table + "external " + Members);

        var second = Schemas.Created([first], Sale + View);

        await Assert
            .That(second)
            .IsEqualTo(
                "module sales\n\nadopt view Revenue {\n  from s in Sale select { s.id; total = s.amount }\n}\n"
            );

        await Assert.That(Schemas.Created([first, second], Sale + View)).IsEmpty();
    }

    [Test]
    public async Task An_external_entity_with_another_name_in_the_database_is_forgotten_first()
    {
        var first = Schemas.Created([], Sale + "@table(\"old_revenue\") external " + Members);

        var second = Schemas.Created([first], Sale + View);

        await Assert.That(second).Contains("drop entity Revenue").And.Contains("create view");
        await Assert.That(second).DoesNotContain("adopt");
        await Assert.That(Schemas.Created([first, second], Sale + View)).IsEmpty();
    }

    [Test]
    public async Task What_referred_to_the_external_entity_lets_go_of_it_before()
    {
        const string note = "entity Note { id: Int @primary";
        var first = Schemas.Created([], Sale + "external " + Members + note + "; of: Revenue }");
        var after = Sale + View + note + " }";

        var second = Schemas.Created([first], after);

        await Assert.That(second).Contains("keep of").And.Contains("adopt view Revenue");
        await Assert.That(Schemas.Created([first, second], after)).IsEmpty();
    }

    // Its rows are not given up without a word: the file stops until somebody says so, and what it then says is read.
    [Test]
    [Arguments("")]
    [Arguments("@table(\"old_revenue\") ")]
    public async Task A_table_of_the_project_is_not_dropped_for_it(string table)
    {
        var first = Schemas.Created([], Sale + table + Members);

        var second = Schemas.Created([first], Sale + View);

        await Assert
            .That(second)
            .Contains("todo")
            .And.Contains("is a view now")
            .And.Contains("write 'drop entity Revenue'")
            .And.Contains("// create view Revenue {");

        await Assert.That(Statements(second)).IsEquivalentTo(["module sales", "todo"]);
        await AssertDecidedAsync([first], second, Sale + View);
    }

    [Test]
    [Arguments(View)]
    [Arguments("external view Revenue { id: Int; total: Int }")]
    public async Task A_table_that_was_kept_before_is_not_dropped_for_it_either(string view)
    {
        var first = Schemas.Created([], Sale + Members);
        var kept = Schemas.Created([first], Sale);

        var third = Schemas.Created([first, kept], Sale + view);

        await Assert.That(kept).Contains("keep entity Revenue");
        await Assert.That(third).Contains("write 'drop entity Revenue'");
        await AssertDecidedAsync([first, kept], third, Sale + view);
    }

    // What a table refers to stays while the table does, and leaves with the next 'create'.
    [Test]
    [Arguments("", "view Revenue { from s in Sale select { s.id } }")]
    [Arguments("", "external view Revenue { id: Int }")]
    [Arguments(
        "external entity Rate { id: Int @primary; shop: Shop } entity Tax { id: Int @primary } ",
        "view Tax { from s in Sale select { s.id } } view Rate { from t in Tax select { t.id } } "
    )]
    public async Task What_it_refers_to_stays_with_it(string before, string views)
    {
        const string shop = "entity Shop { id: Int @primary } ";
        var held = before.Length > 0 ? before : "entity Revenue { id: Int @primary; shop: Shop } ";
        var first = Schemas.Created([], Sale + shop + held);

        var second = Schemas.Created([first], Sale + views);

        await Assert.That(second).Contains("todo").And.DoesNotContain("keep entity");
    }

    [Test]
    [Arguments("external ")]
    [Arguments("@table(\"old_revenue\") external ")]
    public async Task An_entity_that_referred_to_the_external_one_leaves_before(string declared)
    {
        var first = Schemas.Created(
            [],
            Sale
                + declared
                + Members
                + "entity Note { id: Int @primary; of: Revenue } entity Reply { id: Int @primary; to: Note }"
        );

        var second = Schemas.Created([first], Sale + View);

        await Assert.That(second).Contains("keep entity Note").And.Contains("keep entity Reply");
        await Assert.That(Schemas.Created([first, second], Sale + View)).IsEmpty();
    }

    [Test]
    public async Task A_table_that_refers_to_a_key_that_changes_is_not_dropped_either()
    {
        const string shop = "entity Shop { ";

        var first = Schemas.Created(
            [],
            Sale
                + shop
                + "id: Int @primary; code: Int } entity Revenue { id: Int @primary; shop: Shop }"
        );

        var second = Schemas.Created(
            [first],
            Sale + shop + "id: Int; code: Int @primary }\n" + View
        );

        await Assert.That(second).Contains("write 'drop entity Revenue'");

        var decided = Followed(second.Replace("  todo", ""), "Revenue");

        await Assert
            .That(
                Schemas.Created(
                    [first, decided],
                    Sale + shop + "id: Int; code: Int @primary }\n" + View
                )
            )
            .IsEmpty();
    }

    // The table goes on under the other name, so nobody is told to drop it.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_table_that_another_entity_takes_over_is_not_told_to_go(bool isKeptBefore)
    {
        List<string> before = [Schemas.Created([], Sale + Members)];

        if (isKeptBefore)
        {
            before.Add(Schemas.Created(before, Sale));
        }

        var text = Schemas.Created(
            before,
            Sale
                + "@table(\"revenue\") entity Entry { id: Int @primary; total: Int }\n"
                + "@table(\"revenue_v\") "
                + View
        );

        await Assert
            .That(text)
            .Contains("rename entity Revenue to Entry")
            .And.Contains("Once what is left above is decided, write:")
            .And.DoesNotContain("drop entity");
    }

    // The one that refers to the other gives way first, whatever the order of the schema.
    [Test]
    [Arguments("", "", "external entity Invoice", "adopt view Customer")]
    [Arguments(
        "@table(\"old_i\") ",
        "@table(\"old_c\") ",
        "drop entity Invoice",
        "drop entity Customer"
    )]
    [Arguments("", "@table(\"old_c\") ", "external entity Invoice", "drop entity Customer")]
    public async Task Two_external_entities_of_which_one_refers_to_the_other_are_one_file(
        string invoice,
        string customer,
        string first,
        string second
    )
    {
        var before = Schemas.Created(
            [],
            Sale
                + $"{customer}external entity Customer {{ id: Int @primary }} "
                + $"{invoice}external entity Invoice {{ id: Int @primary; customer: Customer }}"
        );

        var text = Schemas.Created([before], Sale + BothViews);

        await Assert
            .That(text.IndexOf(first, StringComparison.Ordinal))
            .IsGreaterThanOrEqualTo(0)
            .And.IsLessThan(text.IndexOf(second, StringComparison.Ordinal));

        await Assert.That(Schemas.Created([before, text], Sale + BothViews)).IsEmpty();
    }

    [Test]
    public async Task Two_external_entities_that_refer_to_each_other_are_one_file()
    {
        var before = Schemas.Created(
            [],
            Sale
                + "external entity Customer { id: Int @primary; last: Invoice? } "
                + "external entity Invoice { id: Int @primary; customer: Customer }"
        );

        var text = Schemas.Created([before], Sale + BothViews);

        await Assert.That(Schemas.Created([before, text], Sale + BothViews)).IsEmpty();
    }

    [Test]
    public async Task An_external_entity_waits_for_the_table_that_refers_to_it()
    {
        var before = Schemas.Created(
            [],
            Sale
                + "external entity Customer { id: Int @primary } entity Invoice { id: Int @primary; customer: Customer }"
        );

        var text = Schemas.Created([before], Sale + BothViews);

        await Assert.That(Statements(text)).IsEquivalentTo(["module sales", "todo", "todo"]);

        await Assert
            .That(text.IndexOf("drop entity Invoice", StringComparison.Ordinal))
            .IsLessThan(text.IndexOf("// adopt view Customer", StringComparison.Ordinal));

        var decided = Followed(text, "Invoice");
        await Assert.That(Schemas.Created([before, decided], Sale + BothViews)).IsEmpty();
    }

    [Test]
    public async Task What_refers_to_the_table_and_leaves_does_so_before_its_todo()
    {
        var before = Schemas.Created(
            [],
            Sale + Members + "entity Note { id: Int @primary; of: Revenue }"
        );

        var text = Schemas.Created([before], Sale + View);

        await Assert.That(text).Contains("keep entity Note");

        await Assert
            .That(Schemas.Created([before, Followed(text, "Revenue")], Sale + View))
            .IsEmpty();
    }

    [Test]
    public async Task A_table_that_was_kept_before_holds_nothing_that_it_referred_to()
    {
        const string shop = "entity Shop { id: Int @primary } ";

        var first = Schemas.Created(
            [],
            Sale + shop + "entity Revenue { id: Int @primary; shop: Shop }"
        );

        var kept = Schemas.Created([first], Sale + shop);

        var third = Schemas.Created([first, kept], Sale + View);

        await Assert.That(third).Contains("keep entity Shop").And.Contains("drop entity Revenue");
    }

    [Test]
    public async Task A_view_that_it_reads_is_made_before_it()
    {
        var first = Schemas.Created([], Sale + Members);

        var after =
            Sale
            + "view Large { from s in Sale where s.amount > 9 select { s.id } } view Revenue { from l in Large select { l.id } }";

        var second = Schemas.Created([first], after);

        await Assert
            .That(second.IndexOf("\ncreate view Large", StringComparison.Ordinal))
            .IsGreaterThan(0)
            .And.IsLessThan(second.IndexOf("todo", StringComparison.Ordinal));

        await Assert.That(Schemas.Created([first, Followed(second, "Revenue")], after)).IsEmpty();
    }

    [Test]
    public async Task A_view_that_reads_it_waits_too()
    {
        var first = Schemas.Created([], Sale + "entity Revenue { id: Int @primary }\n");
        var after = Sale + View + "view Large { from r in Revenue select { r.total } }";

        var second = Schemas.Created([first], after);

        await Assert.That(second).Contains("Once what is left above is decided, write:");
        await Assert.That(Statements(second)).IsEquivalentTo(["module sales", "todo", "todo"]);
    }

    [Test]
    public async Task A_kept_module_that_comes_back_with_views_alone_takes_another_schema()
    {
        const string other = "module reports";
        const string total = "\nview Total { from s in sales.Sale select { s.amount } }";

        var first = Schemas.Created([], Sale, other + total);
        var kept = Schemas.Created([first], Sale);
        var after = new[] { Sale, other + " @schema(\"numbers\")" + total };

        var third = Schemas.Created([first, kept], after);

        await Assert.That(kept).Contains("keep module reports");
        await Assert.That(third).Contains("alter module reports @schema(\"numbers\")");
        await Assert.That(Schemas.Created([first, kept, third], after)).IsEmpty();
    }

    // Only what reads a view that waits waits with it.
    [Test]
    [Arguments("external view Revenue { id: Int; total: Int }")]
    [Arguments("view Revenue { from s in Sale select { s.id } }")]
    public async Task A_view_that_reads_nothing_of_the_table_is_written(string revenue)
    {
        var first = Schemas.Created(
            [],
            "module sales\nentity Sale { id: Int @primary; amount: Int; note: String }\n"
                + Members
                + "view Large { from s in Sale select { s.id; s.note } }"
        );

        var second = Schemas.Created(
            [first],
            Sale + revenue + "\nview Large { from s in Sale select { s.id } }"
        );

        await Assert.That(second).Contains("\nalter view Large");
        await Assert.That(Statements(second).Count(x => x == "todo")).IsEqualTo(1);
    }

    [Test]
    [Arguments("view Revenue { from s in Sale select { s.id } }")]
    public async Task The_only_view_that_reads_it_waits(string revenue)
    {
        var first = Schemas.Created([], Sale + "entity Revenue { id: Int @primary }");

        var second = Schemas.Created(
            [first],
            Sale + revenue + "\nview Large { from r in Revenue select { r.id } }"
        );

        await Assert.That(second).Contains("// create view Large");
        await Assert.That(second).DoesNotContain("\ncreate view Large");
    }

    [Test]
    public async Task A_view_that_reads_it_is_not_written_before_the_todo_of_another()
    {
        var first = Schemas.Created(
            [],
            Sale
                + "entity Alpha { id: Int @primary } entity Cargo { id: Int @primary; alpha: Alpha }"
        );

        var second = Schemas.Created(
            [first],
            Sale
                + "view Alpha { from s in Sale select { s.id; total = s.amount } }\n"
                + "view Basis { from a in Alpha select { a.total } }\n"
                + "view Cargo { from s in Sale select { s.id } }"
        );

        await Assert.That(second).DoesNotContain("\ncreate view Basis");
        await Assert
            .That(second.IndexOf("// create view Basis", StringComparison.Ordinal))
            .IsGreaterThan(second.IndexOf("// create view Alpha", StringComparison.Ordinal));
    }

    [Test]
    public async Task The_module_of_what_the_table_of_a_todo_calls_stays()
    {
        const string first =
            "create module base\n"
            + "create function next_code(): Int = \"public.next_code\"\n"
            + "create module sales\n"
            + "create entity Sale { id: Int @primary; amount: Int }\n"
            + "create entity Revenue { id: Int @primary; code: Int @default(base.next_code()) }\n";

        var second = Schemas.Created([first], Sale + Taken);

        await Assert.That(second).Contains("A default that stays calls a function of this module.");
        await Assert.That(second).Contains("// keep module base");
        await Assert.That(second).DoesNotContain("\nkeep module base");
    }

    // A view that waits holds what it calls: a function with other parameters would not fit its old query.
    [Test]
    public async Task A_function_that_a_waiting_view_calls_is_not_altered()
    {
        const string first =
            "create module sales\n"
            + "create entity Sale { id: Int @primary; amount: Int }\n"
            + Created
            + "create entity Revenue { id: Int @primary }\n"
            + "create view Sized { from r in Revenue select { r.id; n = magnitude(r.id) } }\n";

        var second = Schemas.Created(
            [first],
            Sale
                + Wide
                + Taken
                + "view Sized { from r in Revenue select { r.id; n = magnitude(r.id, 0) } }"
        );

        await Assert.That(second).Contains("A view calls 'magnitude'");
        await Assert.That(second).Contains("// alter function magnitude");
        await Assert.That(second).DoesNotContain("\nalter function");
        await Assert.That(second).Contains("// alter view Sized");
    }

    [Test]
    public async Task The_module_of_a_function_that_a_waiting_view_calls_stays()
    {
        const string first =
            "create module maths\n"
            + Created
            + "create module sales\n"
            + "create entity Sale { id: Int @primary; amount: Int }\n"
            + "create entity Revenue { id: Int @primary }\n"
            + "create view Sized { from r in Revenue select { n = maths.magnitude(r.id) } }\n";

        var second = Schemas.Created(
            [first],
            Sale + Taken + "view Sized { from r in Revenue select { n = r.id } }"
        );

        await Assert.That(second).Contains("A view that stays calls a function of this module.");
        await Assert.That(second).DoesNotContain("\nkeep module maths");
        await Assert.That(second).Contains("// alter view Sized");
    }

    // The view reads nothing of the table, so that it is written and holds nothing back.
    [Test]
    public async Task A_function_that_an_unrelated_view_calls_is_altered()
    {
        const string first =
            "create module sales\n"
            + "create entity Sale { id: Int @primary; amount: Int }\n"
            + Created
            + "create entity Revenue { id: Int @primary }\n"
            + "create view Sized { from s in Sale select { s.id; n = magnitude(s.amount) } }\n";

        var second = Schemas.Created([first], Sale + Wide + Taken + Widened);

        await Assert.That(second).Contains("\nalter function magnitude");
        await Assert.That(second).Contains("\nalter view Sized");
    }

    [Test]
    public async Task The_module_of_a_function_that_an_unrelated_view_left_is_kept()
    {
        const string first =
            "create module maths\n"
            + Created
            + "create module sales\n"
            + "create entity Sale { id: Int @primary; amount: Int }\n"
            + "create entity Revenue { id: Int @primary }\n"
            + "create view Sized { from s in Sale select { s.id; n = maths.magnitude(s.amount) } }\n";

        var second = Schemas.Created(
            [first],
            Sale + Taken + "view Sized { from s in Sale select { s.id; n = s.amount } }"
        );

        await Assert.That(second).Contains("\nalter view Sized");
        await Assert.That(second).Contains("\nkeep module maths");
    }

    // No view calls it yet, so that the one that waits holds nothing back.
    [Test]
    public async Task A_function_that_the_waiting_view_calls_first_is_altered()
    {
        const string first =
            "create module sales\n"
            + "create entity Sale { id: Int @primary; amount: Int }\n"
            + Created
            + "create entity Revenue { id: Int @primary }\n";

        const string view =
            "view Revenue { from s in Sale select { s.id; n = magnitude(s.amount, 0) } }";

        var second = Schemas.Created([first], Sale + Wide + view);

        await Assert.That(second).Contains("\nalter function magnitude");
        await Assert.That(second).Contains("// create view Revenue");
    }

    // The external view is declared by the schema and reads nothing; what reads it comes after it.
    [Test]
    [Arguments("view Large { from r in Revenue select { r.total } }")]
    [Arguments(
        "view Middle { from r in Revenue select { r.id; r.total } } view Large { from m in Middle select { m.id } }"
    )]
    public async Task What_reads_an_external_view_that_waits_comes_after_it(string readers)
    {
        var first = Schemas.Created(
            [],
            Sale + "entity Alpha { id: Int @primary } entity Revenue { id: Int @primary }"
        );

        var second = Schemas.Created(
            [first],
            Sale
                + readers
                + "\nview Alpha { from s in Sale select { s.id } }\nexternal view Revenue { id: Int; total: Int }"
        );

        await Assert.That(second).DoesNotContain("\ncreate view Large");
        await Assert.That(second).DoesNotContain("\ncreate view Middle");
        await Assert
            .That(second.IndexOf("// create view Large", StringComparison.Ordinal))
            .IsGreaterThan(second.IndexOf("// external view Revenue", StringComparison.Ordinal));
    }

    [Test]
    public async Task Every_caller_of_a_function_that_a_waiting_view_calls_waits()
    {
        const string first =
            "create module sales\n"
            + "create entity Sale { id: Int @primary; amount: Int }\n"
            + Created
            + "create entity Revenue { id: Int @primary }\n"
            + "create view Sized { from s in Sale select { s.id; n = magnitude(s.amount) } }\n"
            + "create view Late { from r in Revenue select { r.id; n = magnitude(r.id) } }\n";

        var second = Schemas.Created(
            [first],
            Sale
                + Wide
                + Widened
                + "view Over { from v in Sized select { v.id; v.n } }\n"
                + Taken
                + "view Late { from r in Revenue select { r.id; n = magnitude(r.id, 0) } }"
        );

        await Assert.That(second).Contains("// alter function magnitude");
        await Assert.That(second).Contains("// alter view Sized");
        await Assert.That(second).Contains("// create view Over");
        await Assert.That(second).DoesNotContain("\nalter view");
        await Assert.That(second).DoesNotContain("\ncreate view");
    }

    [Test]
    public async Task A_view_over_a_table_is_listed_after_the_view_that_it_reads()
    {
        var first = Schemas.Created(
            [],
            Sale
                + "entity Alpha { id: Int @primary } entity Cargo { id: Int @primary; alpha: Alpha }"
        );

        var after =
            Sale
            + "view Alpha { from s in Sale select { s.id } }\n"
            + "view Cargo { from a in Alpha select { a.id } }";

        var second = Schemas.Created([first], after);

        var dropsCargo = second.IndexOf("write 'drop entity Cargo'", StringComparison.Ordinal);
        var dropsAlpha = second.IndexOf("write 'drop entity Alpha'", StringComparison.Ordinal);
        var readsAlpha = second.IndexOf("// create view Cargo", StringComparison.Ordinal);

        await Assert.That(dropsCargo).IsBetween(0, dropsAlpha);
        await Assert
            .That(readsAlpha)
            .IsGreaterThan(second.IndexOf("// create view Alpha", StringComparison.Ordinal));

        const string decided =
            "module sales\ndrop entity Cargo\ndrop entity Alpha\n"
            + "create view Alpha { from s in Sale select { s.id } }\n"
            + "create view Cargo { from a in Alpha select { a.id } }\n";

        await Assert.That(Schemas.Created([first, decided], after)).IsEmpty();
    }

    // The table stays and has what the external view declares, so that what reads it reads the table until then.
    [Test]
    [Arguments("")]
    [Arguments("; total: Int")]
    public async Task What_reads_an_external_view_that_the_table_answers_is_written(string more)
    {
        const string first =
            "create module app\n"
            + "create entity Sale { id: Int @primary; note: String }\n"
            + "create entity Revenue { id: Int @primary }\n"
            + "create view Large { from s in Sale select { s.id; s.note } }\n";

        var second = Schemas.Created(
            [first],
            "module app\nentity Sale { id: Int @primary }\nexternal view Revenue { id: Int"
                + more
                + " }\n"
                + "view Large { from r in Revenue select { r.id } }"
        );

        await Assert
            .That(second)
            .IsEqualTo(
                "module app\n\nalter entity Sale {\n  keep note            // drop note\n}\n\n"
                    + ExternalTodoWith(more)
                    + "\nalter view Large {\n  from r in Revenue select { r.id }\n}\n"
            );
    }

    [Test]
    [Arguments("")]
    [Arguments("; total: Int")]
    public async Task A_function_that_such_a_reader_calls_is_altered(string more)
    {
        const string first =
            "create module app\n"
            + Created
            + "create entity Sale { id: Int @primary; amount: Int }\n"
            + "create entity Revenue { id: Int @primary }\n"
            + "create view Late { from r in Revenue select { r.id; n = magnitude(r.id) } }\n";

        var second = Schemas.Created(
            [first],
            "module app\n"
                + Wide
                + "entity Sale { id: Int @primary; amount: Int @default(magnitude(1, 0)) }\n"
                + "external view Revenue { id: Int"
                + more
                + " }\n"
                + "view Late { from r in Revenue select { r.id; n = magnitude(r.id, 0) } }"
        );

        await Assert
            .That(second)
            .IsEqualTo(
                "module app\n\nalter function magnitude(value: Int, least: Int): Int = \"max\"\n\n"
                    + "alter entity Sale {\n  alter amount: Int @default(magnitude(1, 0))\n}\n\n"
                    + ExternalTodoWith(more)
                    + "\nalter view Late {\n  from r in Revenue select { r.id; n = magnitude(r.id, 0) }\n}\n"
            );
    }

    // No table refers to what the external entity refers to, so that it holds nothing for the one that waits.
    [Test]
    public async Task An_external_entity_that_no_table_refers_to_holds_nothing()
    {
        var first = Schemas.Created(
            [],
            "module app\nentity Sale { id: Int @primary }\nentity Shop { id: Int @primary }\n"
                + "entity Revenue { id: Int @primary }\nexternal entity Rate { id: Int @primary; shop: Shop }"
        );

        var second = Schemas.Created(
            [first],
            "module app\nentity Sale { id: Int @primary }\nexternal view Revenue { id: Int }\n"
                + "external view Rate { id: Int }"
        );

        await Assert
            .That(second)
            .IsEqualTo(
                "module app\n\n"
                    + ExternalTodo
                    + "\nexternal view Rate {\n  id: Int\n}\n\nkeep entity Shop     // drop entity Shop\n"
            );
    }

    [Test]
    public async Task An_external_entity_that_a_renamed_one_takes_over_is_not_told_to_go()
    {
        const string sale = "module app\nentity Sale { id: Int @primary; amount: Int }\n";
        const string table = "@table(\"revenue\") external entity ";
        const string members = " { id: Int @primary; total: Int }\n";

        const string view = "@table(\"revenue_v\") view Revenue { from s in Sale select { s.id } }";

        var first = Schemas.Created([], sale + table + "Revenue" + members);

        var second = Schemas.Created([first], sale + table + "Entry" + members + view);

        await Assert
            .That(second)
            .IsEqualTo(
                "module app\n\n// `Entry` has the table of `Revenue`: if it is the same entity, write this instead.\n"
                    + "// rename entity Revenue to Entry\ntodo\n\n// Once what is left above is decided, write:\n"
                    + "// create @table(\"revenue_v\") view Revenue {\n//   from s in Sale select { s.id }\n// }\ntodo\n"
            );

        var decided = string.Join(
            '\n',
            second
                .Split('\n')
                .Where(x => x != "todo" && !x.StartsWith("// `", StringComparison.Ordinal))
                .Where(x => !x.StartsWith("// Once what", StringComparison.Ordinal))
                .Select(x => x.StartsWith("//", StringComparison.Ordinal) ? x[3..] : x)
        );

        await Assert
            .That(Schemas.Created([first, decided], sale + table + "Entry" + members + view))
            .IsEmpty();
    }

    [Test]
    [Arguments("")]
    [Arguments("@table(\"old_i\") ")]
    public async Task One_of_two_external_entities_lets_go_before_the_other_is_forgotten(
        string invoice
    )
    {
        var first = Schemas.Created(
            [],
            Sale
                + "@table(\"old_c\") external entity Customer { id: Int @primary; last: Invoice? }\n"
                + invoice
                + "external entity Invoice { id: Int @primary; customer: Customer }"
        );
        var after =
            Sale
            + "view Customer { from s in Sale select { s.id } }\n"
            + "view Invoice { from s in Sale select { s.id } }";

        var second = Schemas.Created([first], after);

        await Assert
            .That(second.IndexOf("entity Invoice { id: Int @primary }", StringComparison.Ordinal))
            .IsBetween(0, second.IndexOf("drop entity Customer", StringComparison.Ordinal));
        await Assert.That(Schemas.Created([first, second], after)).IsEmpty();
    }

    [Test]
    public async Task A_new_reader_of_what_the_table_has_is_written()
    {
        var first = Schemas.Created([], Sale + "entity Revenue { id: Int @primary }");

        var second = Schemas.Created(
            [first],
            Sale
                + "external view Revenue { id: Int; total: Int }\nview Large { from r in Revenue select { r.id } }"
        );

        await Assert.That(second).Contains("\ncreate view Large");
    }

    [Test]
    public async Task A_reader_of_what_the_table_lacks_waits()
    {
        var first = Schemas.Created([], Sale + "entity Revenue { id: Int @primary }");

        var second = Schemas.Created(
            [first],
            Sale
                + "external view Revenue { id: Int; total: Int }\nview Large { from r in Revenue select { r.total } }"
        );

        await Assert.That(second).Contains("// create view Large");
        await Assert.That(second).DoesNotContain("\ncreate view Large");
    }

    [Test]
    public async Task A_todo_holds_its_view_when_what_it_reads_is_written_above()
    {
        var first = Schemas.Created(
            [],
            Sale + "entity Alpha { id: Int @primary } entity Beta { id: Int @primary }"
        );
        const string middle = "view Middle { from b in Beta select { b.id } }\n";
        const string alpha = "view Alpha { from m in Middle select { m.id } }\n";
        var after = Sale + "external view Beta { id: Int }\n" + middle + alpha;

        var second = Schemas.Created([first], after);

        await Assert.That(second).DoesNotContain("a view that is written below");
        await Assert
            .That(second.IndexOf("// create view Alpha", StringComparison.Ordinal))
            .IsGreaterThan(second.IndexOf("write 'drop entity Alpha'", StringComparison.Ordinal))
            .And.IsLessThan(second.IndexOf("write 'drop entity Beta'", StringComparison.Ordinal));

        // Each 'todo' as it says: the 'drop' of its table, and then what it holds.
        var decided = string.Join(
            '\n',
            second
                .Split('\n')
                .Where(x => x != "todo" && !x.StartsWith("// Once what", StringComparison.Ordinal))
                .Select(x =>
                    x.Contains("had a table", StringComparison.Ordinal)
                        ? $"drop entity {x.Split('\'')[1]}"
                    : x.StartsWith("//", StringComparison.Ordinal) ? x[3..]
                    : x
                )
        );

        await Assert.That(Schemas.Created([first, decided], after)).IsEmpty();
    }

    // A view that is there lets go of a reference before what it referred to is taken away.
    [Test]
    public async Task A_view_lets_go_of_an_entity_before_it_leaves()
    {
        var first = Schemas.Created(
            [],
            Sale
                + "entity Revenue { id: Int @primary }\nexternal entity Note { id: Int @primary; of: Revenue }\n"
                + "external view Board { id: Int; note: Note }"
        );
        var after = Sale + "external view Board { id: Int }\nexternal view Revenue { id: Int }";

        var second = Schemas.Created([first], after);

        await Assert
            .That(second.IndexOf("external view Board", StringComparison.Ordinal))
            .IsBetween(0, second.IndexOf("drop entity Note", StringComparison.Ordinal));
    }

    [Test]
    public async Task A_view_lets_go_of_a_table_before_its_todo()
    {
        var first = Schemas.Created(
            [],
            Sale
                + "entity Revenue { id: Int @primary }\nexternal view Board { id: Int; revenue: Revenue }"
        );
        var after = Sale + "external view Revenue { id: Int }\nexternal view Board { id: Int }";

        var second = Schemas.Created([first], after);

        await Assert
            .That(second.IndexOf("\nexternal view Board", StringComparison.Ordinal))
            .IsBetween(0, second.IndexOf("write 'drop entity Revenue'", StringComparison.Ordinal));
    }

    // It goes on under its other name, so that nothing is said of it as it was.
    [Test]
    public async Task What_a_renamed_external_entity_takes_over_is_not_declared_again()
    {
        const string table = "@table(\"revenue\") external entity ";
        var first = Schemas.Created(
            [],
            Sale
                + "external entity Customer { id: Int @primary }\n"
                + table
                + "Revenue { id: Int @primary; customer: Customer }"
        );

        var second = Schemas.Created(
            [first],
            Sale
                + table
                + "Entry { id: Int @primary }\nexternal view Customer { id: Int }\n"
                + "@table(\"revenue_v\") view Revenue { from s in Sale select { s.id } }"
        );

        await Assert.That(second).DoesNotContain("entity Revenue {");
        await Assert.That(Statements(second).Count(x => x == "todo")).IsEqualTo(3);
    }

    [Test]
    public async Task A_table_that_refers_back_is_kept_before_the_external_entity_is_forgotten()
    {
        var first = Schemas.Created(
            [],
            Sale
                + "@table(\"old_c\") external entity Customer { id: Int @primary; note: Note? }\n"
                + "entity Note { id: Int @primary; of: Customer }"
        );
        var after = Sale + "view Customer { from s in Sale select { s.id } }";

        var second = Schemas.Created([first], after);

        await Assert
            .That(second.IndexOf("keep entity Note", StringComparison.Ordinal))
            .IsBetween(0, second.IndexOf("drop entity Customer", StringComparison.Ordinal));
        await Assert.That(Schemas.Created([first, second], after)).IsEmpty();
    }

    // What is declared later still has its reference to it until then.
    [Test]
    [Arguments(
        "view Middle { from s in Sale select { s.id } }\nview Board { from m in Middle select { m.id } }"
    )]
    [Arguments("view Board { from r in Revenue select { r.id } }")]
    public async Task An_entity_leaves_after_a_view_that_refers_to_it_is_declared(string views)
    {
        var first = Schemas.Created(
            [],
            Sale
                + "entity Revenue { id: Int @primary }\nexternal entity Note { id: Int @primary; of: Revenue }\n"
                + "external view Board { id: Int; note: Note }"
        );
        var after = Sale + "external view Revenue { id: Int }\n" + views;

        var second = Schemas.Created([first], after);

        await Assert
            .That(second.IndexOf("drop entity Note", StringComparison.Ordinal))
            .IsGreaterThan(second.IndexOf("view Board", StringComparison.Ordinal));
    }

    [Test]
    public async Task What_refers_to_nothing_that_leaves_is_not_declared_without_references()
    {
        var first = Schemas.Created(
            [],
            Sale
                + "entity Stock { id: Int @primary }\n"
                + "@table(\"old_c\") external entity Customer { id: Int @primary }\n"
                + "entity Note { id: Int @primary; of: Customer; last: Reply? }\n"
                + "entity Reply { id: Int @primary; to: Note }"
        );

        var second = Schemas.Created(
            [first],
            Sale
                + "@table(\"stock\") entity Item { id: Int @primary }\n"
                + "view Customer { from s in Sale select { s.id } }"
        );

        await Assert.That(second).DoesNotContain("entity Customer { id");
    }

    [Test]
    public async Task An_external_entity_lets_go_with_the_whole_of_its_key()
    {
        var first = Schemas.Created(
            [],
            Sale
                + "@table(\"old_c\") external entity Customer { a: Int; b: Int; note: Note?; rules { primary(a, b) } }\n"
                + "entity Note { id: Int @primary; of: Customer }"
        );
        var after = Sale + "view Customer { from s in Sale select { s.id } }";

        var second = Schemas.Created([first], after);

        await AssertKeepsColumnsAsync(first, second);
        await Assert.That(second).DoesNotContain("entity Customer {");
    }

    // A part of the key that is a reference cannot stay without it, so that the entity is not declared again.
    [Test]
    public async Task A_key_that_holds_a_reference_is_not_cut()
    {
        var first = Schemas.Created(
            [],
            Sale
                + "@table(\"old_c\") external entity Customer { a: Int; note: Note; rules { primary(a, note) } }\n"
                + "entity Note { id: Int @primary; of: Customer? }"
        );

        var second = Schemas.Created(
            [first],
            Sale + "view Customer { from s in Sale select { s.id } }"
        );

        await Assert.That(second).DoesNotContain("entity Customer {");
        await AssertKeepsColumnsAsync(first, second);
    }

    // What one that leaves late refers to is there as long as it is.
    [Test]
    [Arguments("external entity Folder { id: Int @primary; of: Revenue }\n")]
    [Arguments(
        "external entity Folder { id: Int @primary; of: Shelf }\nexternal entity Shelf { id: Int @primary; of: Revenue }\n"
    )]
    public async Task What_an_entity_that_leaves_late_refers_to_leaves_after_it(string chain)
    {
        var first = Schemas.Created(
            [],
            Sale
                + "entity Revenue { id: Int @primary }\n"
                + chain
                + "external entity Note { id: Int @primary; folder: Folder }\nexternal view Board { id: Int; note: Note }"
        );
        var after =
            Sale
            + "external view Revenue { id: Int }\nview Middle { from s in Sale select { s.id } }\n"
            + "view Board { from m in Middle select { m.id } }";

        var second = Schemas.Created([first], after);

        await Assert
            .That(second.IndexOf("drop entity Folder", StringComparison.Ordinal))
            .IsGreaterThan(second.IndexOf("drop entity Note", StringComparison.Ordinal));
    }

    // 'keep' takes away nothing that a view refers to, so that a table does not wait for the view.
    [Test]
    public async Task A_table_that_a_view_still_refers_to_is_kept_at_once()
    {
        var first = Schemas.Created(
            [],
            Sale
                + "@table(\"old_r\") external entity Revenue { id: Int @primary }\n"
                + "entity Note { id: Int @primary; of: Revenue }\nexternal view Board { id: Int; note: Note }"
        );
        var after =
            Sale
            + "view Revenue { from s in Sale select { s.id } }\nview Board { from r in Revenue select { r.id } }";

        var second = Schemas.Created([first], after);

        await Assert
            .That(second.IndexOf("keep entity Note", StringComparison.Ordinal))
            .IsBetween(0, second.IndexOf("drop entity Revenue", StringComparison.Ordinal));
    }

    // What refers to an entity has its columns from what it named there, which is gone once it is declared with less.
    [Test]
    [Arguments("@table(\"old_c\") ", "code: Int @unique", "", "code")]
    [Arguments("", "code: Int @unique", "", "code")]
    [Arguments("@table(\"old_c\") ", "a: Int; b: Int", "; rules { unique(a, b) }", "a, b")]
    [Arguments("", "a: Int; b: Int", "; rules { unique(a, b) }", "a, b")]
    public async Task What_refers_by_other_than_the_key_keeps_its_columns(
        string table,
        string members,
        string rules,
        string by
    )
    {
        var first = Schemas.Created(
            [],
            Sale
                + table
                + "external entity Customer { id: Int @primary; "
                + members
                + "; note: Note?"
                + rules
                + " }\nentity Note { id: Int @primary; of: Customer by ("
                + by
                + ") }"
        );

        var second = Schemas.Created(
            [first],
            Sale + "view Customer { from s in Sale select { s.id } }"
        );

        await AssertKeepsColumnsAsync(first, second);
    }

    // An external entity and a table that refer to each other, away from the views that take a name.
    [Test]
    public async Task A_table_is_kept_before_the_external_entity_that_it_refers_to_is_dropped()
    {
        var first = Schemas.Created(
            [],
            Sale
                + "entity Gamma { id: Int @primary; r0: Beta }\n"
                + "external entity Beta { id: Int @primary; r0: Alpha?; r1: Gamma }\n"
                + "entity Alpha { id: Int @primary }\nexternal view Board { id: Int; r0: Gamma }"
        );
        var after =
            Sale
            + "external view Alpha { id: Int }\nview Middle { from x in Sale select { x.id } }";

        var second = Schemas.Created([first], after);

        await Assert
            .That(second.IndexOf("keep entity Gamma", StringComparison.Ordinal))
            .IsBetween(0, second.IndexOf("drop entity Beta", StringComparison.Ordinal));
    }

    // The table that is kept is all that refers back from the last of the external entities to the first.
    [Test]
    [Arguments(
        "entity Delta { id: Int @primary; code: Int @unique; r0: Gamma }\n"
            + "external entity Gamma { id: Int @primary; r0: Beta }\n"
            + "external entity Beta { id: Int @primary; r0: Delta? by (code); r1: Alpha? }\n"
            + "entity Alpha { id: Int @primary; code: Int @unique }\n"
            + "external view Board { id: Int; r0: Delta; r1: Alpha }",
        "external view Alpha { id: Int }\nview Middle { from x in Sale select { x.id } }\n"
            + "view Board { from x in Middle select { x.id } }",
        "Gamma",
        "Beta"
    )]
    [Arguments(
        "entity Delta { id: Int @primary; code: Int @unique; r0: Beta }\n"
            + "external entity Beta { id: Int @primary; r0: Alpha?; r1: Delta? by (code) }\n"
            + "external entity Alpha { id: Int @primary; r0: Gamma }\n"
            + "entity Gamma { id: Int @primary; code: Int @unique }\n"
            + "external view Board { id: Int; r0: Gamma }",
        "view Board { from x in Sale select { x.id } }\nview Middle { from x in Sale select { x.id } }\n"
            + "external view Gamma { id: Int }",
        "Beta",
        "Alpha"
    )]
    public async Task External_entities_leave_referrers_first_once_the_table_between_them_is_kept(
        string before,
        string after,
        string referrer,
        string referred
    )
    {
        var first = Schemas.Created([], Sale + before);

        var second = Schemas.Created([first], Sale + after);

        await Assert
            .That(second.IndexOf($"drop entity {referrer}\n", StringComparison.Ordinal))
            .IsBetween(0, second.IndexOf($"drop entity {referred}\n", StringComparison.Ordinal));
    }

    // The columns that the replay has of 'Note.of' once it is kept are those that the table has.
    private static async Task AssertKeepsColumnsAsync(string first, string second)
    {
        var before = SchemaShape
            .Of(Schemas.Replayed(first).Modules, NamingConvention.SnakeCase)
            .Entity("sales", "Note")!
            .ColumnsByName["of"];
        var kept = Schemas.Replayed(first, second).Entities.Single(x => x.Entity.Name == "Note");

        await Assert
            .That(kept.References.SelectMany(x => x.Parts).Select(x => x.Column))
            .IsEquivalentTo(before);
    }

    // The external view as it is written, with the members after 'id' that the argument of a test adds.
    private static string ExternalTodoWith(string more) =>
        "// 'Revenue' had a table of this project, and is an external view now. Move the rows that you need, write 'drop entity Revenue', and then:\n"
        + "// external view Revenue {\n//   id: Int\n"
        + more.Replace("; ", "//   ", StringComparison.Ordinal)
        + (more.Length > 0 ? "\n" : "")
        + "// }\ntodo\n";

    private static IEnumerable<string> Statements(string text) =>
        text.Split('\n').Where(x => x.Length > 0 && !x.StartsWith("//", StringComparison.Ordinal));

    // The same where each 'todo' stands: the 'drop' of that table, and then the view.
    private static string Followed(string text, string table) =>
        string.Join(
            '\n',
            text.Split('\n')
                .Where(x => x != "todo")
                .Where(x => !x.StartsWith("// Once what", StringComparison.Ordinal))
                .Where(x => !x.StartsWith("// Its foreign keys", StringComparison.Ordinal))
                .Select(x =>
                    x.Contains("had a table", StringComparison.Ordinal) ? $"drop entity {table}"
                    : x.StartsWith("//", StringComparison.Ordinal) ? x[3..]
                    : x
                )
        );

    // What a person writes who does as the file says.
    private static async Task AssertDecidedAsync(string[] before, string file, string schema)
    {
        var lines = file.Split('\n')
            .Where(x => !x.Contains("had a table", StringComparison.Ordinal))
            .Select(x => x == "todo" ? string.Empty : x.Replace("// ", string.Empty));

        var decided = string.Join('\n', lines)
            .Replace("module sales\n", "module sales\n\ndrop entity Revenue\n");

        await Assert.That(Schemas.Created([.. before, decided], schema)).IsEmpty();
    }
}
