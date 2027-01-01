using System.Linq;
using System.Threading.Tasks;
using Goodb.SourceGeneration.Hovers;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Completions;

/// <summary>What is offered of <c>across_tenants:</c> while a rule is written (118).</summary>
public sealed class AcrossTenantsCompletionTests
{
    private const string Word = "across_tenants";

    [Test]
    [Arguments("rules { unique(code, |); }", true)]
    [Arguments("rules { unique(code, where: id > 0, |); }", true)]
    [Arguments("rules { unique(code, across_tenants: true, |); }", false)]
    [Arguments("rules { index(code, |); }", false)]
    [Arguments("rules { postgres::index(code, |); }", false)]
    [Arguments("rules { primary(code, |); }", false)]
    [Arguments("other: String @unique(|)", false)]
    public async Task It_is_offered_to_the_rules_that_take_it(string written, bool isOffered)
    {
        await Assert.That(Asked.Labels(With(written)).Contains(Word)).IsEqualTo(isOffered);
    }

    // It has no policy, so the word is an error there.
    [Test]
    [Arguments("unique(code, |)", "where")]
    [Arguments("unique(code, across_tenants: |)", null)]
    public async Task A_materialized_view_is_not_offered_it(string rule, string? offered)
    {
        var labels = Asked.Labels(
            With(string.Empty)
                + "\n@materialized view Codes { from s in Shop select { s.id; s.code } "
                + $"rules {{ primary(id); {rule} }} }}"
        );

        await Assert.That(labels).DoesNotContain(Word).And.DoesNotContain("true");

        if (offered is not null)
        {
            await Assert.That(labels).Contains(offered);
        }
    }

    [Test]
    [Arguments("rules { unique(code, across_tenants: |); }", "true")]
    [Arguments("rules { unique(code, where: id > 0, across_tenants: |); }", "true")]
    [Arguments("rules { index(code, across_tenants: |); }", "")]
    public async Task True_alone_is_offered_after_it(string written, string expected)
    {
        await Assert.That(string.Join(',', Asked.Labels(With(written)))).IsEqualTo(expected);
    }

    [Test]
    [Arguments("unique")]
    [Arguments("no_overlap")]
    public async Task The_hover_says_what_it_is(string rule)
    {
        var told = AnnotationTelling.OfRule(rule)!.Value;

        await Assert.That(told.Declaration).Contains("[, across_tenants: true]");
        await Assert.That(told.Comment).Contains("meant for the rows of every tenant");
    }

    private static string With(string written) =>
        $"module app\n\nentity Shop {{ id: Int @primary; code: String; {written} }}";
}
