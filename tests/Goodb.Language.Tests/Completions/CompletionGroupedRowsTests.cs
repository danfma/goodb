using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Projects;

namespace Goodb.SourceGeneration.Completions;

/// <summary>What is offered after <c>group</c>, where only a row of the query or '{' may stand (#301).</summary>
public sealed class CompletionGroupedRowsTests
{
    private const string Schema = """
        module shop

        entity Customer {
            id: Int @primary
            name: String
        }

        entity Order {
            id: Int @primary
            customer: Customer
            total: Decimal
        }

        """;

    private const string Lets = """
        query q() {
            from o in Order
            join c in Customer on c.id == o.customer.id
            let doubled = o.total * 2
            let buyer = o.customer
            let whole = o
            let others = (from x in Order select x.total)
            group 
        """;

    private const string Rest = " by id = o.id into g\n    select { g.id }\n}";

    [Test]
    public async Task After_group_only_the_rows_are_offered()
    {
        var labels = Asked.Labels(Schema + Lets + "|" + Rest);

        await Assert.That(labels).IsEquivalentTo(["o", "c"]);
    }

    // What the build says of each name, so that the list above is that of the compiler.
    [Test]
    [Arguments("o", false)]
    [Arguments("c", false)]
    [Arguments("doubled", true)]
    [Arguments("buyer", true)]
    [Arguments("whole", true)]
    [Arguments("others", true)]
    public async Task The_build_takes_after_group_the_rows_alone(string name, bool isRefused)
    {
        var codes = Codes(Schema + Lets + name + Rest);

        await Assert.That(codes.Contains("ORM616")).IsEqualTo(isRefused);
    }

    [Test]
    public async Task A_row_of_an_outer_query_is_neither_offered_nor_taken()
    {
        const string Before =
            Schema + "query q() { from o in Order select { o.id; n = (from p in Order group ";

        const string After = " by p.id into g select count(g)) } }";

        var labels = Asked.Labels(Before + "|" + After);

        await Assert.That(labels).IsEquivalentTo(["p"]);
        await Assert.That(Codes(Before + "o" + After)).Contains("ORM616");
        await Assert.That(Codes(Before + "p" + After)).DoesNotContain("ORM616");
    }

    // A row of another source than an entity is a row too, and what is offered is taken with no error at all.
    [Test]
    [Arguments("from r in Order join c in Customer on c.id == r.customer.id group ", "r")]
    [Arguments("from r in Order join c in Customer on c.id == r.customer.id group ", "c")]
    [Arguments("let q = (from x in Order select { x.id }) from r in q group ", "r")]
    [Arguments("from r in (from x in Order select { x.id }) group ", "r")]
    public async Task An_offered_row_is_taken(string before, string row)
    {
        var start = Schema + "query q() { " + before;
        const string After = " by id = r.id into g select { g.id } }";

        await Assert.That(Asked.Labels(start + "|" + After)).Contains(row);
        await Assert.That(Codes(start + row + After)).IsEmpty();
    }

    private static List<string> Codes(string text) =>
        [
            .. ProjectCheck
                .Run([new ProjectFile("/sample/a.goql", text)], RepositoryProjects.Settings)
                .Diagnostics.Select(x => x.Descriptor.Id),
        ];
}
