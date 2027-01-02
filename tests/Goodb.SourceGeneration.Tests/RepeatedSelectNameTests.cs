using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// A name that is written twice in a <c>select</c> is an error at the second one, wherever a record is made of it (#323).
/// </summary>
public sealed class RepeatedSelectNameTests
{
    private const string Schema = """
        module app

        entity Customer { id: Int @primary; name: String; orders: Bag<Order> }
        entity Order { id: Int @primary; total: Int; customer: Customer; lines: Bag<Line> }
        entity Line { id: Int @primary; total: Int; order: Order }
        """;

    // Each place has '$' where the members of the row 'o' are.
    private static readonly (string Place, string Unit, string Id)[] Places =
    [
        ("unit", "query q() { from o in Order select { $ } }", "ORM028"),
        ("rowless", "query q() { select { a = 1; b = (from o in Order select { $ }) } }", "ORM028"),
        ("one list", "query q() { select (from o in Order select { $ }) }", "ORM028"),
        (
            "nested",
            "query q() { from c in Customer select { c.id; list = (from o in c.orders select { $ }) } }",
            "ORM028"
        ),
        (
            "nested with a join",
            "query q() { from c in Customer select { c.id; list = (from o in Order join l in o.lines where o.customer.id == c.id select { $ }) } }",
            "ORM028"
        ),
        (
            "nested into",
            "query q() { from c in Customer select { c.id; list = (from o in c.orders select { $ } into My.Type) } }",
            "ORM028"
        ),
        (
            "nested distinct",
            "query q() { from c in Customer select { c.id; list = (from o in c.orders select distinct { $ }) } }",
            "ORM028"
        ),
        (
            "nested with a group",
            "query q() { from c in Customer select { c.id; list = (from r in Order group r by r.id, r.total into o select { $ }) } }",
            "ORM028"
        ),
        (
            "let",
            "query q() { let list = (from o in Order select { $ }); select { a = list; b = 1 } }",
            "ORM028"
        ),
        (
            "let read twice",
            "query q() { let list = (from o in Order select { $ }); select { a = list; b = list } }",
            "ORM028"
        ),
        (
            "let of a row",
            "query q() { from c in Customer let list = (from o in c.orders select { $ }) select { c.id; list } }",
            "ORM028"
        ),
        (
            "nested over a source",
            "query q() { select { a = 1; b = (from o in (from r in Order select { r.id; r.total }) select { $ }) } }",
            "ORM028"
        ),
        (
            "source of a nested query",
            "query q() { from c in Customer select { c.id; list = (from e in (from o in Order select { $ }) select { e.id }) } }",
            "ORM687"
        ),
        ("source", "query q() { from e in (from o in Order select { $ }) select e }", "ORM687"),
        (
            "source named by let",
            "query q() { let rows = (from o in Order select { $ }); from e in rows select e }",
            "ORM687"
        ),
        (
            "also",
            "query q() { from e in (from l in Line select { l.id }) also (from o in Order select { $ }) select e }",
            "ORM687"
        ),
        (
            "shape",
            "query q() { from r in Order select r { id; list = (from o in Order select { $ }) } }",
            "ORM028"
        ),
        ("view", "view V { from o in Order select { $ } }", "ORM028"),
        (
            "view of a source",
            "view V { from e in (from o in Order select { $ }) select { e.id } }",
            "ORM687"
        ),
        (
            "group",
            "query q() { from r in Order group r by r.id, r.total into o select { $ } }",
            "ORM028"
        ),
    ];

    // What is written twice, and the name of the second one.
    private static readonly (string Members, string Second)[] Repetitions =
    [
        ("o.id;\n o.id", "id"),
        ("o.id;\n id = o.total", "id"),
        ("id = o.total;\n o.id", "id"),
        ("x = o.id;\n x = o.total", "x"),
        ("total_sum = o.id;\n totalSum = o.total", "totalSum"),
    ];

    // Members that are only listed take no 'into' (ORM059), which is said before their names are read.
    public static IEnumerable<(string Place, string Unit, string Id, string Second)> Table() =>
        from place in Places
        from repetition in Repetitions
        where place.Place != "nested into" || repetition.Members.Contains('=')
        select (
            place.Place,
            place.Unit.Replace("$", repetition.Members, StringComparison.Ordinal),
            place.Id,
            repetition.Second
        );

    [Test]
    [MethodDataSource(nameof(Table))]
    public async Task Repeated_name_is_refused_at_the_second_one(
        string place,
        string unit,
        string id,
        string second
    )
    {
        var goql = $"{Schema}\n{unit}";
        var diagnostics = Diagnostics(goql);

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo([id]).Because(place);

        var message = diagnostics[0].GetMessage(CultureInfo.InvariantCulture);
        await Assert.That(message).Contains($"'{second}'");
        await Assert.That(message).Contains("write another name before '='");

        if (id == "ORM028")
        {
            await Assert.That(message).Contains("list it once, or");
        }

        await Assert.That(LineOf(diagnostics[0])).IsEqualTo(LastLineOf(goql));
    }

    [Test]
    [Arguments("query q() { from o in Order select o { id;\n id } }")]
    [Arguments("query q() { from o in Order select o { id;\n id = o.total } }")]
    [Arguments("query q() { from o in Order select o { id; customer: { name;\n name } } }")]
    [Arguments("query q() { from o in Order select o { id; lines: { id;\n id } } }")]
    [Arguments(
        "query q() { from c in Customer select { c.id; list = (from o in c.orders select o { id;\n id }) } }"
    )]
    [Arguments(
        "query q() { from c in Customer select { c.id; list = (from o in c.orders select o { id; customer: { name;\n name } }) } }"
    )]
    [Arguments("mutation m() { delete Order o where o.id == 1 returning one { o.id;\n o.id } }")]
    public async Task Repeated_member_of_a_shape_or_returning_is_refused(string unit)
    {
        var goql = $"{Schema}\n{unit}";
        var diagnostics = Diagnostics(goql);

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM028"]);
        await Assert.That(LineOf(diagnostics[0])).IsEqualTo(LastLineOf(goql));
    }

    // A reference with a shape takes no '=', and neither does what a mutation returns.
    [Test]
    [Arguments(
        "query q() { from o in Order select o { id; id } }",
        "; list it once, or write another name before '='"
    )]
    [Arguments(
        "query q() { from o in Order select o { id; id = o.total } }",
        "; list it once, or write another name before '='"
    )]
    [Arguments(
        "query q() { from o in Order select o { customer: { id }; customer: { name } } }",
        "; select it once"
    )]
    [Arguments(
        "mutation m() { delete Order o where o.id == 1 returning one { o.id; o.id } }",
        "; list it once, or write another name before '=', as 'order_id = o.id'"
    )]
    public async Task Repeated_name_says_what_can_be_written_there(string unit, string advice)
    {
        var message = Diagnostics($"{Schema}\n{unit}")
            .Single()
            .GetMessage(CultureInfo.InvariantCulture);

        await Assert.That(message).EndsWith(advice);
    }

    // The record of each has the name of the member, which only another name of the unit helps where no '=' can stand.
    [Test]
    [Arguments(
        "query q() { from n in Named select n { id; q_result: { id } } }",
        "; rename the query"
    )]
    [Arguments(
        "query q() { from n in Named select n { id; m_result } into My.Type } query m() { from n in Named select n { id; m_result } }",
        "; write another name before '='"
    )]
    [Arguments(
        "mutation m() { delete Named n where n.id == 1 returning one { n.id; n.m_result } }",
        "; write another name before '=', as 'named_m_result = n.m_result'"
    )]
    public async Task Name_of_the_record_says_what_can_be_written_there(string unit, string advice)
    {
        const string named = "entity Named { id: Int @primary; m_result: Int; q_result: Customer }";

        var diagnostic = Diagnostics($"{Schema}\n{named}\n{unit}").Single();

        await Assert.That(diagnostic.Id).IsEqualTo("ORM115");
        await Assert.That(diagnostic.GetMessage(CultureInfo.InvariantCulture)).EndsWith(advice);
    }

    // What a 'let' names is planned for each member that reads it, and what refuses a shape in it is said once.
    [Test]
    [Arguments("item = c.name { id }")]
    [Arguments("item = c.by_id[1] { missing }")]
    [Arguments("item = c.by_id[\"a\"] { id }")]
    public async Task What_refuses_the_shape_of_an_item_is_said_once(string member)
    {
        var schema = Schema.Replace(
            "orders: Bag<Order>",
            "orders: Bag<Order>; by_id: Map<Int, Order>(key: id)",
            StringComparison.Ordinal
        );

        var goql =
            $"{schema}\nquery q() {{ let list = (from c in Customer select {{ c.id; {member} }}); select {{ a = list; b = list }} }}";

        await Assert.That(Diagnostics(goql)).Count().IsEqualTo(1);
    }

    [Test]
    [Arguments("{ equals = o.id }", "ORM115")]
    [Arguments("{ q_result_list = o.id }", "ORM115")]
    [Arguments("{ _ = o.id } into My.Copied", "ORM115")]
    [Arguments("{ clone = o.id; clone = o.total } into My.Copied", "ORM028")]
    public async Task Name_that_C_sharp_cannot_take_is_refused_in_a_nested_query(
        string selected,
        string id
    )
    {
        var goql =
            $"{Schema}\nquery q() {{ from c in Customer select {{ c.id; list = (from o in c.orders select {selected}) }} }}";

        await Assert.That(Diagnostics(goql).Select(x => x.Id)).IsEquivalentTo([id]);
    }

    // No record is made of these, or no two of its members have one name.
    [Test]
    [Arguments(
        "query q() { from c in Customer select { c.id; orders = (from o in c.orders select { c.name; o.id }) } }"
    )]
    [Arguments(
        "query q() { from c in Customer select { c.id; list = (from o in c.orders select { o.id; other = o.id }) } }"
    )]
    [Arguments(
        "query q() { from c in Customer select { c.id; list = (from o in c.orders select { clone = o.id } into My.Copied) } }"
    )]
    [Arguments(
        "query q() { from c in Customer select { c.id; list = (from o in c.orders select { q_result_list = o.id } into My.Listed) } }"
    )]
    [Arguments("query q() { select count(from o in Order select { o.id; o.id }) }")]
    public async Task What_gives_C_sharp_that_compiles_is_accepted(string unit)
    {
        var goql = $"{Schema}\n{unit}";

        await Assert.That(Diagnostics(goql)).IsEmpty();

        await Assert
            .That(
                GeneratedCodeCompilation.Errors(
                    goql,
                    """
                    namespace My
                    {
                        public sealed class Copied(int Clone) { public int Value => Clone; }

                        public sealed record Listed(int QResultList);
                    }
                    """
                )
            )
            .IsEmpty();
    }

    private static int LineOf(Diagnostic diagnostic) =>
        diagnostic.Location.GetLineSpan().StartLinePosition.Line;

    // The second name is written on a line of its own, the last one.
    private static int LastLineOf(string goql) => goql.Split('\n').Length - 1;

    private static ImmutableArray<Diagnostic> Diagnostics(string goql) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", goql))
            .RunGenerators(CSharpCompilation.Create("Test"), CancellationToken.None)
            .GetRunResult()
            .Diagnostics;
}
