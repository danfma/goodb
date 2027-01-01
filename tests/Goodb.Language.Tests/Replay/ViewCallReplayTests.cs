using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Language.Tests.Replay;

/// <summary>A view of a migration (099) that calls a function of the database (042).</summary>
public sealed class ViewCallReplayTests
{
    private const string Created = """
        create module sales
        create function magnitude(value: Int): Int = "abs"
        create entity Sale { id: Int @primary; amount: Int }
        """;

    private const string Sized =
        "module sales; create view Sized { from s in Sale select { s.id; n = magnitude(s.amount) } }";

    private const string Distinct = "create function distinct(value: Int): Int = \"abs\"";

    private const string Counted =
        "create view Counted { from s in Sale select { s.id; n = sum(from t in Sale select distinct(t.amount)) } }";

    [Test]
    [Arguments("")]
    [Arguments("@materialized ")]
    public async Task The_view_calls_the_function_of_its_module(string annotation)
    {
        var sized = Sized.Replace("view Sized", annotation + "view Sized");

        await Assert.That(Sql(Created, sized)).Contains("\"abs\"(");
    }

    [Test]
    public async Task A_view_over_it_is_read_too()
    {
        var sql = Sql(
            Created,
            Sized + "\ncreate view Big { from v in Sized where magnitude(v.n) > 1 select { v.n } }"
        );

        await Assert.That(sql.Split("\"abs\"(").Length).IsEqualTo(3);
    }

    // The modules of the project are not known where one file is read.
    [Test]
    public async Task The_function_may_be_of_another_module()
    {
        const string shop = """
            create module shop
            create entity Item { id: Int @primary; size: Int }
            create view Sized { from i in Item select { n = sales.magnitude(i.size) } }
            """;

        await Assert.That(Sql(Created, shop)).Contains("\"abs\"(");

        await Assert
            .That(Replayed.Said(Created, shop, "module sales; drop function magnitude"))
            .Contains("The view 'shop.Sized' still calls 'magnitude'");

        await Assert
            .That(Replayed.Said(Created, shop, "drop entity sales.Sale\ndrop module sales"))
            .Contains("calls 'sales.magnitude', which is not declared");

        await Assert
            .That(Replayed.Said(shop))
            .Contains("calls 'sales.magnitude', which is not declared");
    }

    [Test]
    public async Task A_name_before_a_method_is_not_a_module()
    {
        var said = Replayed.Said(
            Created,
            "module sales; create entity Shop { id: Int @primary; name: String }; create view Odd { from s in Shop let t = s.name where t.Contains(\"a\") select { s.id } }"
        );

        await Assert.That(said).Contains("ORM236").And.Contains("'std.contains(t, \"a\")'");
        await Assert.That(said).DoesNotContain("not declared");
    }

    // Another file declares the function, and the one of the view does not know it (105).
    [Test]
    public async Task A_name_of_the_language_is_the_call_where_the_module_declares_that_function()
    {
        const string named =
            "module sales; create view Named { from s in Sale select { s.id; n = length(s.name) } }";

        const string sale =
            "create module sales; create entity Sale { id: Int @primary; name: String }";

        await Assert.That(Sql(sale, named)).DoesNotContain("\"own_length\"(");

        var declared = "module sales; create function length(value: String): Int = \"own_length\"";

        await Assert.That(Sql(sale, declared, named)).Contains("\"own_length\"(");

        await Assert
            .That(Replayed.Said(sale, declared, named, "module sales; drop function length"))
            .Contains("The view 'Named' still calls 'length'");

        await Assert
            .That(
                Replayed.Said(
                    sale,
                    declared,
                    named.Replace("length(", "std.length(", System.StringComparison.Ordinal),
                    "module sales; drop function length"
                )
            )
            .IsEmpty();
    }

    [Test]
    public async Task Distinct_is_the_call_where_the_module_declares_that_function()
    {
        await Assert.That(Sql(Created, $"module sales; {Counted}")).Contains("DISTINCT");

        var called = Sql(Created, $"module sales; {Distinct}; {Counted}");

        await Assert.That(called).Contains("\"abs\"(");
        await Assert.That(called).DoesNotContain("DISTINCT");
    }

    // Read as distinct values, the two arguments are no value.
    [Test]
    public async Task Distinct_with_two_arguments_can_only_be_the_call()
    {
        const string both =
            "create view Counted { from s in Sale select { n = sum(from t in Sale select distinct(t.amount, t.id)) } }";

        const string function = "create function distinct(one: Int, two: Int): Int = \"mod\"";

        await Assert.That(Sql(Created, $"module sales; {function}; {both}")).Contains("\"mod\"(");

        await Assert
            .That(Replayed.Said(Created, $"module sales; {both}"))
            .Contains("calls 'distinct', which is not declared");
    }

    // A file that was applied before the call was read cannot be written again (#346): what is no call there stays what it was.
    [Test]
    [Arguments("create function distinct(value: String): Int = \"length\"", "(t.amount)")]
    [Arguments("create function distinct(one: Int, two: Int): Int = \"mod\"", "(t.amount)")]
    [Arguments("create function distinct(value: Int): String = \"chr\"", "(t.amount) * 2")]
    public async Task Distinct_that_cannot_be_the_call_is_distinct_values(
        string function,
        string selected
    )
    {
        var view =
            $"create view Odd {{ from s in Sale select {{ n = count(from t in Sale select distinct {selected}) }} }}";

        var sql = Sql(Created, $"module sales; {function}; {view}");

        await Assert.That(sql).Contains("DISTINCT");
        await Assert.That(sql).IsEqualTo(Sql(Created, $"module sales; {view}"));

        await Assert
            .That(
                Replayed.Said(
                    Created,
                    $"module sales; {function}; {view}",
                    "module sales; drop function distinct"
                )
            )
            .IsEmpty();
    }

    // One that names what a later statement of its file makes is the call, and is refused where the function does not take it.
    [Test]
    public async Task Distinct_over_what_a_later_statement_makes_is_the_call()
    {
        static string File(string taken) =>
            $$"""
                module sales
                create function distinct(value: {{taken}}): Int = "f"
                create view Odd { from t in More select { t.id; n = sum(from o in More select distinct (o.size)) } }
                create entity More { id: Int @primary; size: Int }
                """;

        await Assert.That(Sql(Created, File("Int"))).Contains("\"f\"(");
        await Assert.That(Replayed.Said(Created, File("String"))).Contains("'distinct'");
    }

    // What it is at its statement stays: a function that takes the value later in the file does not make it the call.
    [Test]
    public async Task Distinct_values_stay_when_the_function_changes_after_them()
    {
        var sql = Sql(
            Created,
            $"module sales; create function distinct(value: String): Int = \"f\"; {Counted}; alter function distinct(value: Int): Int = \"f\""
        );

        await Assert.That(sql).Contains("DISTINCT");
    }

    // Neither reading says anything there. A query in parentheses is no value, with the function and without it.
    [Test]
    [Arguments("(t.missing)", "missing")]
    [Arguments("(from u in Sale take 1 select u.amount)", "a query in parentheses is a collection")]
    public async Task Distinct_of_what_is_no_value_is_refused(string selected, string said)
    {
        var view =
            $"create view Odd {{ from s in Sale select {{ n = count(from t in Sale select distinct {selected}) }} }}";

        await Assert
            .That(Replayed.Said(Created, $"module sales; {Distinct}; {view}"))
            .Contains(said);
    }

    // It is read as it was where it was written, and never as another query later.
    [Test]
    public async Task A_call_that_a_later_file_breaks_is_not_distinct_values()
    {
        await Assert
            .That(
                Replayed.Said(
                    Created,
                    $"module sales; {Distinct}; {Counted}",
                    "module sales; alter function distinct(value: String): Int = \"length\""
                )
            )
            .Contains("'alter view'");
    }

    [Test]
    [Arguments("delete Sized v where v.n > 1")]
    [Arguments("update Sized v where v.n > 1 set { v.n = 1 }")]
    [Arguments("insert Sized v { v.n = 1 }")]
    public async Task A_data_statement_over_a_view_that_cannot_be_read_there_is_refused(
        string statement
    )
    {
        const string altered =
            "module sales; alter function magnitude(value: Int, least: Int): Int = \"max\"";

        var written = Replayed.Said(Created, Sized, $"{altered}\n{statement}");

        await Assert.That(written).Contains("ORM239 0003(2,");
        await Assert.That(written).Contains("'Sized' is a view, which is read and never written");
    }

    [Test]
    public async Task A_data_statement_calls_none_and_still_knows_the_view()
    {
        await Assert
            .That(Replayed.Said(Created, Sized, "module sales\ndelete Sized v where v.n > 1"))
            .Contains("'Sized' is a view");
    }

    [Test]
    public async Task A_function_stays_while_a_view_calls_it()
    {
        await Assert
            .That(Replayed.Said(Created, Sized, "module sales; drop function magnitude"))
            .Contains("ORM236 0003(1,15): The view 'Sized' still calls 'magnitude'");

        await Assert
            .That(
                Replayed.Said(
                    Created,
                    Sized,
                    "module sales; drop view Sized; drop function magnitude"
                )
            )
            .IsEmpty();
    }

    [Test]
    public async Task What_it_calls_may_change_with_the_view()
    {
        const string other =
            "module sales; alter function magnitude(value: Int, least: Int): Int = \"max\"";

        await Assert.That(Replayed.Said(Created, Sized, other)).Contains("'alter view'");

        await Assert
            .That(
                Sql(
                    Created,
                    Sized,
                    other
                        + "; alter view Sized { from s in Sale select { n = magnitude(s.amount, 0) } }"
                )
            )
            .Contains("\"max\"(");
    }

    private static string Sql(params string[] migrations) =>
        string.Join(
            "\n",
            ReplayedViewRules
                .ViewsOf(Replayed.State(migrations), NamingConvention.SnakeCase)
                .Select(x => PostgreSqlRenderer.Instance.Render(x.Statement))
        );
}
