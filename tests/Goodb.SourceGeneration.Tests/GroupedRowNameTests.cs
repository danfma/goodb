using System.Linq;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// The name that <c>from x in g</c> gives to a row of the group (#432): it is a new one or that of the row that was grouped,
/// and never that of another source or of a <c>let</c>, which would read another row than it says.
/// </summary>
public sealed class GroupedRowNameTests
{
    private const string Schema = """
        module app

        entity Reader {
          id: Int @primary
          name: String
          loans: Set<Loan>
        }

        entity Loan {
          id: Int @primary
          reader: Reader
          kind: String
          pages: Int
          returned_at: DateTime?
        }

        """;

    private const string LeftJoined =
        "from a in Loan left join b in Loan on b.reader.id == a.reader.id && b.kind == \"digital\" ";

    [Test]
    // The query of the issue: it was built, and read the rows of 'a'.
    [Arguments(
        LeftJoined
            + "group a by a.reader.id into g where count(from b in g where b.returned_at is null) == 0 select { g.id }",
        "ORM617 'b' was another row before 'group', and 'g' holds the rows of 'a'; use a new name, or group what you need of both, as in 'group { a.…; b?.returned_at } by … into g'"
    )]
    [Arguments(
        "from a in Loan join b in Loan on b.reader.id == a.reader.id group a by a.kind into g select { g.kind; n = sum(from b in g where b.kind == \"x\" select b.pages) }",
        "ORM617 'b' was another row before 'group', and 'g' holds the rows of 'a'; use a new name, or group what you need of both, as in 'group { a.…; b.kind; b.pages } by … into g'"
    )]
    // The row that was grouped may be that of the 'join'.
    [Arguments(
        "from a in Loan join b in Loan on b.reader.id == a.reader.id group b by b.kind into g select { g.kind; n = max(from a in g select a.pages) }",
        "ORM617 'a' was another row before 'group', and 'g' holds the rows of 'b'; use a new name, or group what you need of both, as in 'group { b.…; a.pages } by … into g'"
    )]
    // Or that of a 'left join', which is read with '?.'.
    [Arguments(
        LeftJoined
            + "group b by a.kind into g select { g.kind; n = max(from a in g select a.pages) }",
        "ORM617 'a' was another row before 'group', and 'g' holds the rows of 'b'; use a new name, or group what you need of both, as in 'group { b?.…; a.pages } by … into g'"
    )]
    // Nothing that is read through the name is a value of that row.
    [Arguments(
        "from a in Loan join r in Reader on r.id == a.reader.id group a by a.kind into g select { g.kind; n = count(from r in g); m = count(from x in g where x.pages > 1) }",
        "ORM617 'r' was another row before 'group', and 'g' holds the rows of 'a'; use a new name, or group what you need of both, as in 'group { a.…; r.… } by … into g'"
    )]
    [Arguments(
        "from a in Loan join r in Reader on r.id == a.reader.id group a by a.kind into g select { g.kind; n = sum(from r in g select r.pages) }",
        "ORM617 'r' was another row before 'group', and 'g' holds the rows of 'a'; use a new name, or group what you need of both, as in 'group { a.…; r.… } by … into g'"
    )]
    [Arguments(
        "from a in Loan let long = a.pages * 2; group a by a.kind into g select { g.kind; n = count(from long in g where long.pages > 1) }",
        "ORM617 'long' was declared before 'group', and 'g' holds the rows of 'a'; use a new name, or include it in 'group { … }' to read it from 'g'"
    )]
    // One before the 'from' is still there after the group, and no row takes its name.
    [Arguments(
        "let least = 1; from a in Loan where a.pages > least group a by a.kind into g select { g.kind; n = count(from least in g where least.pages > 1) }",
        "ORM064 'least' cannot be used as a name: a 'let' of the query has it"
    )]
    // A shape is none of the rows that it was made of.
    [Arguments(
        "from a in Loan join b in Loan on b.reader.id == a.reader.id group { a.pages; other = b.pages } by a.kind into g select { g.kind; n = sum(from a in g select a.other) }",
        "ORM617 'a' was before 'group', and 'g' holds what 'group { … }' names; use a new name"
    )]
    [Arguments(
        "from a in Loan group { a.pages } by a.kind into g select { g.kind; n = sum(from a in g select a.pages) }",
        "ORM617 'a' was before 'group', and 'g' holds what 'group { … }' names; use a new name"
    )]
    [Arguments(
        "from a in Loan let long = a.pages * 2; group { long } by a.kind into g select { g.kind; n = sum(from long in g select long.long) }",
        "ORM617 'long' was before 'group', and 'g' holds what 'group { … }' names; use a new name"
    )]
    public async Task A_name_of_another_row_before_the_group_is_refused(
        string body,
        string expected
    )
    {
        await Assert
            .That(string.Join('\n', Filled.Diagnostics(Schema, $"query q() {{ {body} }}")))
            .IsEqualTo(expected);
    }

    [Test]
    public async Task It_is_refused_in_a_view()
    {
        var diagnostics = Filled.Diagnostics(
            Schema,
            "view Busy { from a in Loan join b in Loan on b.reader.id == a.reader.id group a by reader_id = a.reader.id into g select { g.reader_id; n = count(from b in g where b.returned_at is null) } }"
        );

        await Assert
            .That(string.Join('\n', diagnostics))
            .IsEqualTo(
                "ORM617 'b' was another row before 'group', and 'g' holds the rows of 'a'; use a new name, or group what you need of both, as in 'group { a.…; b.returned_at } by … into g'"
            );
    }

    [Test]
    public async Task Rows_that_were_refused_say_nothing_of_the_name()
    {
        var diagnostics = Filled.Diagnostics(
            Schema,
            "query q() { from a in Loan join b in Loan on b.id == a.id group other by a.kind into g select { g.kind; n = count(from b in g) } }"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM616");
    }

    [Test]
    public async Task It_is_told_at_the_name()
    {
        const string Unit =
            "query q() { from a in Loan join b in Loan on b.id == a.id group a by a.kind into g select { g.kind; n = count(from b in g) } }";

        var location = GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", Schema + Unit))
            .RunGenerators(Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("Filled"))
            .GetRunResult()
            .Diagnostics.Single(x => x.Id == "ORM617")
            .Location;

        await Assert
            .That(location.SourceSpan.Start)
            .IsEqualTo((Schema + Unit).IndexOf("b in g", System.StringComparison.Ordinal));
    }

    [Test]
    [Arguments("a")]
    [Arguments("x")]
    public async Task The_name_of_the_row_that_was_grouped_and_a_new_one_stay(string name)
    {
        var unit =
            $"query q() {{ {LeftJoined} let long = a.pages * 2; group a by a.kind into g select {{ g.kind; n = count(from {name} in g where {name}.returned_at is null) }} }}";

        await Assert.That(Filled.Diagnostics(Schema, unit)).IsEmpty();

        await Assert
            .That(Filled.Generated(Schema, unit))
            .Contains("FILTER (WHERE \"a\".\"returned_at\" IS NULL)");
    }

    // The message led to 'from b in g', which is refused now.
    [Test]
    [Arguments(
        LeftJoined
            + "group a by a.reader.id into g where count(from x in g where b.returned_at is null) == 0 select { g.id }",
        "ORM617 'b' was before 'group', and 'g' holds the rows of 'a'; group what you need of both, as in 'group { a.…; b?.returned_at } by … into g', or make it a key of 'by'"
    )]
    [Arguments(
        "from a in Loan join r in Reader on r.id == a.reader.id group a by a.kind into g select { g.kind; n = count(r.loans) }",
        "ORM617 'r' was before 'group', and 'g' holds the rows of 'a'; group what you need of both, as in 'group { a.…; r.… } by … into g', or make it a key of 'by'"
    )]
    [Arguments(
        "from a in Loan group { a.pages } by a.kind into g select { g.kind; a.pages }",
        "ORM617 'a' was before 'group'; include what you need of it in 'group { … }' to read it from 'g', or make it a key of 'by'"
    )]
    [Arguments(
        "from a in Loan group a by a.kind into g select { g.kind; a.pages }",
        "ORM617 'a' was before 'group'; read it through 'from a in g' or make it a key of 'by'"
    )]
    public async Task A_row_read_after_the_group_is_told_what_builds(string body, string expected)
    {
        await Assert
            .That(string.Join('\n', Filled.Diagnostics(Schema, $"query q() {{ {body} }}")))
            .IsEqualTo(expected);
    }

    [Test]
    public async Task The_shape_that_is_advised_builds()
    {
        const string Unit =
            $"query q() {{ {LeftJoined} group {{ a.pages; b?.returned_at }} by a.reader.id into g where count(from x in g where x.returned_at is null) == 0 select {{ g.id; n = sum(from x in g select x.pages) }} }}";

        await Assert.That(Filled.Diagnostics(Schema, Unit)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Unit)).IsEmpty();
    }

    // The user wrote no name for the row of 'g.each', so none from before the group is in its way.
    [Test]
    [Arguments("from a in Loan join each in Loan on each.id == a.id group a by a.kind")]
    [Arguments("from a in Loan let each = a.pages * 2; group a by a.kind")]
    [Arguments("from each in Loan group { each.pages } by each.kind")]
    [Arguments("from each in Loan group each by each.kind")]
    [Arguments("from a in Loan let each = a.pages; group { each; a.pages } by a.kind")]
    [Arguments(
        "from each in Loan join each2 in Loan on each2.id == each.id group each2 by each.kind"
    )]
    public async Task The_short_form_of_an_aggregate_reads_a_group_after_a_row_named_each(
        string grouped
    )
    {
        const string Short = "sum(g.each.pages)";
        const string Long = "sum(from x in g select x.pages)";

        string Unit(string sum) =>
            $"query q() {{ {grouped} into g select {{ g.kind; n = {sum} }} }}";

        await Assert.That(Filled.Diagnostics(Schema, Unit(Short))).IsEmpty();

        // What is generated has the source too.
        await Assert
            .That(Filled.Generated(Schema, Unit(Short)).Replace(Short, Long))
            .IsEqualTo(Filled.Generated(Schema, Unit(Long)));
    }

    [Test]
    public async Task A_query_that_a_message_shows_takes_no_name_of_a_function()
    {
        const string Head =
            "function x(a: Int): Int { a } query q() { from a in Loan group a by a.kind into g select { n = ";

        await Assert
            .That(Filled.Diagnostics(Schema, $"{Head}sum(g.pages) }} }}").Single())
            .Contains("'sum(from x2 in g select x2.pages)'");

        await Assert
            .That(Filled.Diagnostics(Schema, $"{Head}sum(from x in g select x.pages) }} }}"))
            .IsNotEmpty();

        await Assert
            .That(Filled.Diagnostics(Schema, $"{Head}sum(from x2 in g select x2.pages) }} }}"))
            .IsEmpty();
    }

    // Each message that shows a query over the group gives its row a name that builds.
    [Test]
    [Arguments("n = sum(g)", "sum(from x2 in g select …)")]
    [Arguments("n = sum(g.kind)", "sum(from x2 in g select …)")]
    [Arguments("n = sum(g.pages)", "sum(from x2 in g select x2.pages)")]
    [Arguments("n = g.kind == \"a\" ? g : 1", "sum(from x2 in g select …)")]
    [Arguments("n = g.pages + 1", "from x2 in g")]
    [Arguments("n = sum(g.each.pages * 2)", "sum(from x2 in g select x2.pages * 2)")]
    public async Task A_query_over_the_group_that_a_message_shows_takes_a_name_that_builds(
        string member,
        string shown
    )
    {
        const string Head =
            "query q() { from a in Loan join x in Loan on x.id == a.id group a by a.kind into g select { ";

        var diagnostics = Filled.Diagnostics(Schema, $"{Head}{member} }} }}");

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).Contains($"'{shown}'");

        var written = shown.Contains("select") ? shown.Replace("…", "x2.pages") : $"count({shown})";

        await Assert.That(Filled.Diagnostics(Schema, $"{Head}n = {written} }} }}")).IsEmpty();
    }
}
