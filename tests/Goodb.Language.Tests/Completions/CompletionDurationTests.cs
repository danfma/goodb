using System.Linq;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Completions;

/// <summary>Feature 126: a duration is offered beside the instant that it moves, and nowhere else.</summary>
public sealed class CompletionDurationTests
{
    private const string Header = """
        module app

        entity Lease {
          id: Int @primary
          until: DateTime
          shown: LocalDateTime
          day: Date
        }

        """;

    [Test]
    [Arguments("from l in Lease where l.until + |")]
    [Arguments("from l in Lease where l.shown - |")]
    [Arguments("from l in Lease where l.until < now() - |")]
    [Arguments("from l in Lease where l.until < datetime(l.day, \"00:00\", \"UTC\") + |")]
    [Arguments("from l in Lease where l.until + minutes(1) + |")]
    [Arguments("from l in Lease where (at) + |")]
    [Arguments("from l in Lease let ends = l.until + | select l")]
    public async Task Offers_the_durations_alone_beside_an_instant(string body) =>
        await Assert
            .That(string.Join(' ', LabelsAt($"query q(at: DateTime) {{ {body} }}")))
            .IsEqualTo("hours minutes seconds");

    [Test]
    [Arguments("l.until += |")]
    [Arguments("l.shown -= |")]
    public async Task Offers_them_alone_after_a_compound_assignment(string assignment) =>
        await Assert
            .That(
                string.Join(
                    ' ',
                    LabelsAt(
                        $"mutation m(at: DateTime) {{ update Lease l where l.id == 1 set {{ {assignment} }} }}"
                    )
                )
            )
            .IsEqualTo("hours minutes seconds");

    [Test]
    [Arguments("from l in Lease where l.until < |")]
    [Arguments("from l in Lease where l.id + |")]
    [Arguments("from l in Lease where l.day + |")]
    [Arguments("from l in Lease order by |")]
    [Arguments("from l in Lease select { value = | }")]
    [Arguments("from l in Lease where l.until + minutes(|)")]
    public async Task Offers_none_where_no_instant_is_moved(string body)
    {
        var labels = LabelsAt($"query q(at: DateTime) {{ {body} }}");

        await Assert.That(labels).IsNotEmpty();
        await Assert.That(labels).DoesNotContain("minutes");
    }

    [Test]
    public async Task One_that_the_module_hides_is_offered_with_its_library() =>
        await Assert
            .That(
                LabelsAt(
                    "function minutes(n: Int): Int = \"abs\"\nquery q() { from l in Lease where l.until + | }"
                )
            )
            .Contains("std.minutes");

    // A check has no scope of a unit, and asks the types of its entity.
    [Test]
    [Arguments("rules { check(until > until + |) }")]
    [Arguments("rules { check(shown - | < shown) }")]
    [Arguments("rules { check(until > (until) + |) }")]
    [Arguments("rules { check(until > until + minutes(1) + |) }")]
    [Arguments("rules { check(until > (until ?? until) - |) }")]
    [Arguments("rules { check(until > until + std.|) }")]
    [Arguments("moved: DateTime @check(moved > until + |)")]
    public async Task A_check_offers_the_durations_alone_beside_an_instant(string written) =>
        await Assert
            .That(
                string.Join(
                    ' ',
                    LabelsAt($"entity Visit {{ until: DateTime; shown: LocalDateTime; {written} }}")
                )
            )
            .IsEqualTo("hours minutes seconds");

    [Test]
    public async Task A_check_of_a_scalar_offers_them_beside_its_value() =>
        await Assert
            .That(string.Join(' ', LabelsAt("scalar Moment extending DateTime @check(value + |)")))
            .IsEqualTo("hours minutes seconds");

    [Test]
    [Arguments("rules { check(until > |) }")]
    [Arguments("rules { check(id + | > 0) }")]
    [Arguments("rules { check(id > length(|)) }")]
    [Arguments("rules { check(until > until + minutes(|)) }")]
    [Arguments("rules { check(until > std.|) }")]
    public async Task A_check_offers_no_duration_where_no_instant_is_moved(string written)
    {
        var labels = LabelsAt($"entity Visit {{ id: Int; until: DateTime; {written} }}");

        await Assert.That(labels).IsNotEmpty();
        await Assert.That(labels).DoesNotContain("minutes");
    }

    private static string[] LabelsAt(string unit) =>
        [.. Asked.At(Header + unit).Items.Select(x => x.Label).Order()];
}
