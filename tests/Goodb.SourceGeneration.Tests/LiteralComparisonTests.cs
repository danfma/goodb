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
        await Assert.That(Diagnose(predicate)).IsEmpty();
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

    private static string[] Diagnose(string predicate) =>
        UnitRun.Diagnostics($"query q() {{ from a in Article where {predicate} select a }}");
}
