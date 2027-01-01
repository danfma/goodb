using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Completions;

/// <summary>What is offered while a <c>postgres::no_overlap</c> is written (108).</summary>
public sealed class NoOverlapCompletionTests
{
    [Test]
    [Arguments("postgres::no_overlap(|);", "code,ends,id,starts")]
    [Arguments(
        "postgres::no_overlap(starts, |);",
        "across_tenants,code,ends,id,includes_end,language,name,per,where"
    )]
    [Arguments(
        "postgres::no_overlap(starts, ends, |);",
        "across_tenants,code,id,includes_end,language,name,per,where"
    )]
    [Arguments("postgres::no_overlap(starts, ends, includes_end: |);", "false,true")]
    [Arguments(
        "postgres::no_overlap(starts, ends, includes_end: true, |);",
        "across_tenants,language,name,per,where"
    )]
    [Arguments("postgres::index(starts, includes_end: |);", "")]
    [Arguments("postgres::no_overlap(starts, ends, across_tenants: |);", "true")]
    [Arguments("postgres::no_overlap(starts, ends, per: |);", "code,id")]
    [Arguments("postgres::no_overlap(starts, ends, per: (code, |));", "id")]
    [Arguments("postgres::no_overlap(starts, ends, using: |);", "")]
    public async Task It_is_offered_what_it_takes(string rule, string expected)
    {
        var labels = Asked.Labels(WithRule(rule));

        await Assert
            .That(string.Join(',', System.Linq.Enumerable.Order(labels)))
            .IsEqualTo(expected);
    }

    [Test]
    public async Task It_is_offered_among_the_rules_with_its_database_alone()
    {
        var labels = Asked.Labels(WithRule("|"));

        await Assert.That(labels).Contains("postgres::no_overlap");
        await Assert.That(labels).DoesNotContain("no_overlap");
    }

    [Test]
    public async Task Its_hover_says_that_the_end_may_be_included()
    {
        var told = Hovers.AnnotationTelling.OfRule("no_overlap")!.Value;

        await Assert.That(told.Declaration).Contains("[, includes_end: true]");
        await Assert.That(told.Comment).Contains("'check(start <= end)'");
    }

    private static string WithRule(string rule) =>
        "module app\n\nentity Stay { id: Int @primary; code: String; starts: DateTime; ends: DateTime; "
        + $"rules {{ {rule} }} }}";
}
