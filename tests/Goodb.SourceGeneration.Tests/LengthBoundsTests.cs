using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Feature 066: <c>@length(min, max)</c> is one constraint of two bounds.</summary>
public sealed class LengthBoundsTests
{
    [Test]
    public async Task Two_bounds_are_one_check_of_both()
    {
        var generated = Generated("a: String @length(1, 4096);");

        await Assert
            .That(generated)
            .Contains(
                "CONSTRAINT \"t_a_len\" CHECK (length(\"a\") >= 1 AND length(\"a\") <= 4096)"
            );
        await Assert.That(generated).DoesNotContain("minlen");
    }

    [Test]
    public async Task The_text_of_one_bound_is_as_it_was()
    {
        var generated = Generated("a: String @length(8, 8);");

        await Assert.That(generated).Contains("CONSTRAINT \"t_a_len\" CHECK (length(\"a\") = 8)");
    }

    [Test]
    public async Task A_scalar_passes_both_bounds_on()
    {
        var generated = Generated(
            "a: Code;",
            "scalar Code extending String @length(2, 8, name: \"code_size\");"
        );

        await Assert
            .That(generated)
            .Contains("CONSTRAINT \"code_size\" CHECK (length(\"a\") >= 2 AND length(\"a\") <= 8)");
    }

    [Test]
    [Arguments("a: String @length(3, 2);")]
    [Arguments("a: String @length(1, 2, 3);")]
    [Arguments("a: String @length(1, \"2\");")]
    [Arguments("a: String @length(-1, 2);")]
    public async Task What_is_no_length_of_two_bounds_is_refused(string member)
    {
        await Assert.That(Reported(member)).IsEquivalentTo(["ORM118"]);
    }

    [Test]
    [Arguments("a: String @length(5, 3);", "'length'", "5 is over 3")]
    [Arguments("a: Bytes @length(10, 9);", "'length'", "10 is over 9")]
    [Arguments("a: Int @range(5, 3);", "'range'", "5 is over 3")]
    [Arguments("a: Decimal @range(\"10.5\", 9);", "'range'", "10.5 is over 9")]
    public async Task A_least_over_the_most_is_said(string member, string constraint, string order)
    {
        var said = Run(member, "").Diagnostics.Single(x => x.Id == "ORM118");

        await Assert
            .That(said.GetMessage(CultureInfo.InvariantCulture))
            .IsEqualTo($"Constraint {constraint} takes the least and then the most, and {order}");
    }

    [Test]
    [Arguments("a: String @length(3, 3);")]
    [Arguments("a: Bytes @length(1, 2);")]
    [Arguments("a: String @length(1, 9) @min_length(2) @max_length(8);")]
    public async Task What_is_accepted_beside_other_bounds(string member)
    {
        await Assert.That(Reported(member)).IsEmpty();
    }

    [Test]
    public async Task Two_lengths_of_one_member_are_one_annotation_twice()
    {
        await Assert
            .That(Reported("a: String @length(3, 3) @length(1, 9);"))
            .IsEquivalentTo(["ORM107"]);
    }

    private static string Generated(string member, string declarations = "") =>
        string.Join("\n", Run(member, declarations).GeneratedTrees);

    private static List<string> Reported(string member) =>
        [
            .. Run(member, "")
                .Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error)
                .Select(x => x.Id)
                .Distinct(),
        ];

    private static GeneratorDriverRunResult Run(string member, string declarations)
    {
        var goql = $$"""
            module app;

            {{declarations}}

            entity T {
              id: Int @primary;
              {{member}}
            }
            """;

        return GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", goql))
            .RunGenerators(CSharpCompilation.Create("Test"), CancellationToken.None)
            .GetRunResult();
    }
}
