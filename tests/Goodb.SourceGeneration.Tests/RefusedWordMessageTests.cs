using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>What a unit says when a value, a binding or a negation stands where it cannot.</summary>
public sealed class RefusedWordMessageTests
{
    [Test]
    [Arguments("query q() { from a in Article order by a.id take true select a }", "ORM001 ")]
    [Arguments("query q() { from a in Article order by a.id skip null select a }", "ORM001 ")]
    [Arguments("query q() { from a in Article where a.done when true select a }", "ORM001 ")]
    [Arguments(
        "mutation m(id: Uuid) { with d = (delete Tag t where t.id == id); delete Article a where a.id == id when d }",
        "ORM069 "
    )]
    public async Task Each_is_named_for_what_it_is(string unit, string code)
    {
        var diagnostics = UnitRun.Diagnostics(unit);

        await Assert.That(diagnostics[0]).StartsWith(code);
    }

    [Test]
    public async Task A_negated_parameter_says_that_the_condition_still_reads_a_member()
    {
        var diagnostics = UnitRun.Diagnostics(
            "query q(flag: Bool) { from a in Article where a.done && !flag select a }"
        );

        await Assert
            .That(diagnostics[0])
            .Contains("'flag == false' inside a condition that reads a member");
    }

    [Test]
    public async Task A_condition_without_any_member_name_asks_for_one_through_the_alias()
    {
        var diagnostics = UnitRun.Diagnostics(
            "query q(flag: Bool) { from a in Article where flag == false select a }"
        );

        await Assert.That(diagnostics[0]).Contains("as in 'a.id == …'");
    }
}
