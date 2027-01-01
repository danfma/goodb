using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Completions;

/// <summary>An index is offered the functions that it may call, and a call the members that it may take (101).</summary>
public sealed class IndexCallCompletionTests
{
    private const string Schema = """
        module app

        function lower(value: String): String = "lower"
        function next_id(): Uuid = postgres::"gen_random_uuid"

        entity Shop { id: Int @primary }

        """;

    [Test]
    [Arguments("index(|);")]
    [Arguments("index(name desc, |);")]
    [Arguments("unique(|);")]
    [Arguments("postgres::index(|);")]
    public async Task A_member_of_an_index_is_offered_the_functions_that_take_one(string rule)
    {
        var labels = Asked.Labels(WithRule(rule));

        await Assert.That(labels).Contains("name");
        await Assert.That(labels).Contains("lower");
        await Assert.That(labels).DoesNotContain("next_id");
    }

    [Test]
    public async Task What_follows_a_module_is_its_functions_that_take_a_member()
    {
        await Assert.That(Asked.Labels(WithRule("index(app.|);"))).IsEquivalentTo(["lower"]);
    }

    [Test]
    [Arguments("index(lower(|));")]
    [Arguments("unique(lower(|), where: name != \"\");")]
    public async Task A_call_is_offered_the_values_of_the_entity(string rule)
    {
        await Assert.That(Asked.Labels(WithRule(rule))).IsEquivalentTo(["id", "name"]);
    }

    [Test]
    [Arguments("primary(|);")]
    [Arguments("postgres::index(name, include: |);")]
    public async Task What_takes_no_call_is_offered_no_function(string rule)
    {
        await Assert.That(Asked.Labels(WithRule(rule))).DoesNotContain("lower");
    }

    [Test]
    public async Task A_unique_is_offered_what_its_nulls_are()
    {
        await Assert.That(Asked.Labels(WithRule("unique(name, |);"))).Contains("distinct_nulls");
        await Assert.That(Asked.Labels(WithRule("index(name, |);"))).DoesNotContain("nulls");

        await Assert
            .That(Asked.Labels(WithRule("unique(name, distinct_nulls: |);")))
            .IsEquivalentTo(["true", "false"]);
    }

    // Those of an extension of the row (106), which an index takes as it takes a call.
    [Test]
    [Arguments("index(|);", true)]
    [Arguments("unique(name, |);", true)]
    [Arguments("postgres::index(|);", true)]
    [Arguments("index(initial, |);", false)]
    [Arguments("primary(|);", false)]
    [Arguments("postgres::index(name, include: |);", false)]
    [Arguments("index(lower(|));", false)]
    public async Task A_computed_member_is_offered_where_an_index_takes_it(
        string rule,
        bool isOffered
    )
    {
        var labels = Asked.Labels(WithRule(rule) + " extension User { initial { this.name } }");

        await Assert.That(labels.Contains("initial")).IsEqualTo(isOffered);
    }

    // One that the table keeps (116) is a column, which 'include:' takes.
    [Test]
    [Arguments("index(|);", true)]
    [Arguments("postgres::index(name, include: |);", true)]
    [Arguments("postgres::index(name, include: (shop, |));", true)]
    [Arguments("primary(|);", false)]
    public async Task A_member_that_the_table_keeps_is_offered_where_a_column_is_taken(
        string rule,
        bool isOffered
    )
    {
        var labels = Asked.Labels(
            WithRule(rule) + " extension User { initial @stored { this.name } }"
        );

        await Assert.That(labels.Contains("initial")).IsEqualTo(isOffered);
    }

    [Test]
    [Arguments("initial @| { this.name }", true)]
    [Arguments("initial: String @| { this.name }", true)]
    [Arguments("initial @st|", true)]
    public async Task The_annotation_is_offered_after_a_member_of_a_row(
        string member,
        bool isOffered
    )
    {
        var labels = Asked.Labels(WithRule("index(name);") + $" extension User {{ {member} }}");

        await Assert.That(labels.Contains("stored")).IsEqualTo(isOffered);
        await Assert.That(labels).DoesNotContain("primary");
        await Assert.That(labels).DoesNotContain("default");
    }

    private static string WithRule(string rule) =>
        Schema
        + $"entity User {{ id: Int @primary; name: String; shop: Shop; rules {{ {rule} }} }}";
}
