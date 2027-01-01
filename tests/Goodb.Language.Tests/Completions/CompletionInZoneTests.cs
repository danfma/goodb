using System.Linq;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Completions;

/// <summary>Feature 093: completion of <c>in zone</c> and of the members of a date and of a time.</summary>
public sealed class CompletionInZoneTests
{
    private const string Header = """
        module app

        session tz: String

        entity Sale {
          id: Int @primary
          name: String
          sold_at: DateTime
          at: LocalDateTime
          on: Date
        }

        """;

    [Test]
    [Arguments("query q() { from s in Sale where s.sold_at in | }")]
    [Arguments("query q() { from s in Sale let local = s.sold_at in | }")]
    public async Task Offers_zone_after_an_instant(string unit) =>
        await Assert.That(LabelsAt(unit)).Contains("zone");

    [Test]
    [Arguments("query q() { from s in Sale where s.id in | }")]
    [Arguments("query q() { from s in Sale where s.at in | }")]
    [Arguments("query q() { from s in Sale where s.sold_at not in | }")]
    public async Task Does_not_offer_zone_after_anything_else(string unit) =>
        await Assert.That(LabelsAt(unit)).DoesNotContain("zone");

    [Test]
    public async Task Offers_what_may_name_a_zone()
    {
        var labels = LabelsAt(
            "query q(place: String, size: Int) { from s in Sale let local = s.sold_at in zone | }"
        );

        await Assert.That(labels).Contains("place");
        await Assert.That(labels).Contains("s");
        await Assert.That(labels.Any(x => x.Contains("tz"))).IsTrue();
        await Assert.That(labels).DoesNotContain("size");
    }

    [Test]
    [Arguments("s.at.|", "date day hour month time year")]
    [Arguments("s.on.|", "day month year")]
    [Arguments("(s.sold_at in zone \"UTC\").|", "date day hour month time year")]
    [Arguments("local.|", "date day hour month time year")]
    [Arguments("local.date.|", "day month year")]
    [Arguments("s.sold_at.|", "")]
    [Arguments("(s.sold_at + minutes(5)).|", "")]
    [Arguments("(s.at + minutes(5)).|", "date day hour month time year")]
    [Arguments("(s.on + 1).|", "day month year")]
    [Arguments("(s.on - 1).|", "day month year")]
    [Arguments("(s.on - s.at.date).|", "")]
    [Arguments("(s.on - \"2026-01-01\").|", "")]
    [Arguments("(\"2026-01-01\" - s.on).|", "")]
    public async Task Offers_the_members_of_the_type(string written, string members)
    {
        var labels = LabelsAt(
            $"query q() {{ from s in Sale let local = s.sold_at in zone \"UTC\"; where {written} }}"
        );

        await Assert.That(string.Join(' ', labels)).IsEqualTo(members);
    }

    private static string[] LabelsAt(string unit) =>
        [.. Asked.At(Header + unit).Items.Select(x => x.Label)];
}
