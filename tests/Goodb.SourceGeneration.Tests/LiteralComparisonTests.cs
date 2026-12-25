using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Whether two literals can be compared does not depend on which one is written first.</summary>
public sealed class LiteralComparisonTests
{
    [Test]
    [Arguments("1 < 2.5")]
    [Arguments("2.5 > 1")]
    [Arguments("(1) == 1.0")]
    [Arguments("1 <= 3000000000")]
    [Arguments("3000000000 >= 1")]
    [Arguments("-1 < 2.5")]
    public async Task Numbers_compare_in_either_order(string predicate)
    {
        await Assert.That(Diagnose($"a.done || {predicate}")).IsEmpty();
    }

    [Test]
    [Arguments("1 == \"1\"")]
    [Arguments("\"1\" == 1")]
    [Arguments("true == 1")]
    [Arguments("1 == true")]
    public async Task Values_of_other_types_are_refused_in_either_order(string predicate)
    {
        var diagnostics = Diagnose(predicate);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM065");
    }

    // Only a number beyond the range of its own type is refused where no type is expected of it.
    [Test]
    public async Task A_number_no_type_can_hold_is_refused_by_the_name_of_the_widest_one()
    {
        var diagnostics = Diagnose("1 < 100000000000000000000000000000");

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).Contains("is not a value of type Decimal");
    }

    // A number with a fraction that takes its type from nothing else is a Double (025 FR-004).
    [Test]
    public async Task A_fraction_beyond_a_decimal_is_a_double()
    {
        await Assert.That(Diagnose("a.done || 1 < 100000000000000000000000000000.0")).IsEmpty();
    }

    private static string[] Diagnose(string predicate) =>
        UnitRun.Diagnostics($"query q() {{ from a in Article where {predicate} select a }}");
}
