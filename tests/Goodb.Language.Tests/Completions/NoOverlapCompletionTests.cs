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
    [Arguments("postgres::no_overlap(starts, |);", "code,ends,id,language,name,per,where")]
    [Arguments("postgres::no_overlap(starts, ends, |);", "code,id,language,name,per,where")]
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

    private static string WithRule(string rule) =>
        "module app\n\nentity Stay { id: Int @primary; code: String; starts: DateTime; ends: DateTime; "
        + $"rules {{ {rule} }} }}";
}
