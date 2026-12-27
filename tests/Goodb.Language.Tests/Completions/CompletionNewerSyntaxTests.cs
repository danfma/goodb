using Goodb.SourceGeneration.Names;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Completions;

// Feature 039: completion over missing values (052), row locks (059), SQL checks (061), the column types of functions
// (062), and scalars as parameter types (045).
public sealed class CompletionNewerSyntaxTests
{
    private const string Shop = """
        module shop;

        scalar Sku extending String @max_length(8);

        entity Writer {
            id: Int @primary;
            name: String;
        }

        entity Book {
            id: Int @primary;
            sku: Sku;
            title: String?;
            writer: Writer;
        }

        """;

    private static readonly string[] Locks =
    [
        "for update",
        "for no key update",
        "for share",
        "for key share",
    ];

    [Test]
    public async Task A_row_lock_is_offered_where_a_query_takes_one()
    {
        var afterSource = Query("from b in Book |");
        var afterPage = Query("from b in Book order by b.id take 1 | select b");
        var written = Query("from b in Book for update | select b");

        await Assert.That(afterSource.Intersect(Locks)).IsEquivalentTo(Locks);
        await Assert.That(afterPage.Intersect(Locks)).IsEquivalentTo(Locks);

        await Assert.That(written).IsEquivalentTo(["of", "skip locked", "nowait", "select"]);
    }

    [Test]
    [Arguments("from b in Book skip 1 | select b")]
    [Arguments("from b in Book take 1 where b.id > 1 | select b")]
    [Arguments("from b in Book select b |")]
    [Arguments("from b in Book let w = (from x in Writer |) select b")]
    public async Task A_row_lock_is_not_offered_where_it_is_refused(string body)
    {
        await Assert.That(Query(body).Intersect(Locks)).IsEmpty();
    }

    [Test]
    [Arguments("for |", "update,no key update,share,key share")]
    [Arguments("for no | select b", "key update")]
    [Arguments("for no key | select b", "update")]
    [Arguments("for update skip | select b", "locked")]
    [Arguments("for update of b | select b", "skip locked,nowait,select")]
    [Arguments("for update nowait | select b", "select")]
    public async Task What_is_left_of_a_row_lock_is_offered(string written, string expected)
    {
        await Assert.That(Query("from b in Book " + written)).IsEquivalentTo(expected.Split(','));
    }

    [Test]
    public async Task A_row_lock_names_the_rows_that_surely_exist()
    {
        const string Joined =
            "from b in Book join w in Writer on w.id == b.writer.id "
            + "left join o in Writer on o.id == b.id ";

        var first = Query(Joined + "for update of | select b");
        var second = Query(Joined + "for update of b, | select b");

        await Assert.That(first).IsEquivalentTo(["b", "w"]);
        await Assert.That(second).IsEquivalentTo(["w"]);
    }

    [Test]
    public async Task A_project_of_sqlite_alone_is_offered_no_row_lock()
    {
        var settings = RepositoryProjects.Settings with { RunsOnSqliteAlone = true };
        const string Body = "query q() { from b in Book | }";
        var labels = Asked.At(Shop + Body, settings).Items.Select(x => x.Label).ToList();

        await Assert.That(labels).Contains("where");
        await Assert.That(labels.Intersect(Locks)).IsEmpty();
    }

    [Test]
    public async Task Null_is_offered_where_a_value_is_assigned_and_not_in_a_comparison()
    {
        var assigned = Asked.Labels(
            Shop + "mutation m() { update Book b where b.id == 1 set { b.title = | } }"
        );
        var compared = Query("from b in Book where b.title == | select b");

        await Assert.That(assigned).Contains("null");
        await Assert.That(compared).DoesNotContain("null");
    }

    [Test]
    [Arguments("query q(sku: |) { from b in Book select b }")]
    [Arguments("query q(sku: optional |) { from b in Book select b }")]
    [Arguments("query q(skus: List<|>) { from b in Book select b }")]
    public async Task A_scalar_without_a_csharp_type_types_a_parameter(string unit)
    {
        await Assert.That(Asked.Labels(Shop + unit)).Contains("Sku");
    }

    [Test]
    public async Task A_check_is_offered_its_name_and_its_language()
    {
        var member = Asked.Labels(
            "module shop;\nentity P { id: Int @primary; n: Int @check(\"n > 1\", |); }"
        );

        var ofEntity = Asked.Labels(
            "module shop;\n@postgres::check(\"n > 1\", |)\nentity P { id: Int @primary; n: Int; }"
        );

        await Assert.That(member).Contains("name").And.Contains("language");
        await Assert.That(ofEntity).Contains("name").And.Contains("language");
    }

    [Test]
    [Arguments("hull(b.title)")]
    [Arguments("shop::hull(b.title)")]
    public async Task The_result_of_a_function_is_offered_the_methods_of_its_type(string call)
    {
        var labels = Asked.Labels(
            Shop
                + "function hull(a: String?): String = \"hull\";\n"
                + $"query q() {{ from b in Book where {call}.| select b }}"
        );

        await Assert.That(labels).Contains("Contains");
    }

    [Test]
    [Arguments("function f(a: String @|): Int = \"f\";")]
    [Arguments("function f(a: String): String @| = \"f\";")]
    public async Task A_column_type_is_offered_to_a_value_of_a_function(string function)
    {
        await Assert
            .That(Asked.Labels("module shop;\n" + function))
            .IsEquivalentTo(["postgres::column_type"]);
    }

    private static IReadOnlyList<string> Query(string body) =>
        Asked.Labels(Shop + "query q() { " + body + " }");
}
