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

    // The build refuses it too, and distinct values are not what it says there.
    [Test]
    public async Task A_query_that_cannot_be_read_with_the_function_is_refused()
    {
        const string view =
            "create view Odd { from s in Sale select { n = count(from t in Sale select distinct (from u in Sale select u.amount)) } }";

        await Assert
            .That(Replayed.Said(Created, $"module sales; {Distinct}; {view}"))
            .Contains("has a function 'distinct'");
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
