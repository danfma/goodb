using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A bound of a constraint is a value of the member's type.</summary>
public sealed class ConstraintBoundTests
{
    // Larger than the largest float, which is about 3.4e38.
    private const string BeyondFloat = "1000000000000000000000000000000000000000";

    private static readonly string BeyondDouble = "1" + new string('0', 400);

    [Test]
    [Arguments("Float", "min")]
    [Arguments("Float", "max")]
    [Arguments("Float", "min_exclusive")]
    [Arguments("Float", "max_exclusive")]
    [Arguments("Double", "min")]
    [Arguments("Double", "max")]
    public async Task Bound_beyond_the_range_of_the_type_is_refused(string type, string constraint)
    {
        var bound = type == "Float" ? BeyondFloat : BeyondDouble;

        await Assert.That(Report(type, $"{constraint}({bound})")).IsEquivalentTo(["ORM058"]);
    }

    [Test]
    [Arguments("Float", "range(0, 1000000000000000000000000000000000000000)")]
    [Arguments("Float", "range(min = 1000000000000000000000000000000000000000, max = 1)")]
    [Arguments("Float", "max(\"abc\")")]
    [Arguments("Double", "min(true)")]
    public async Task Bound_that_is_not_a_number_of_the_type_is_refused(
        string type,
        string constraint
    )
    {
        await Assert.That(Report(type, constraint)).IsEquivalentTo(["ORM058"]);
    }

    [Test]
    [Arguments("Float", "range(0, 100000000000000000000)")]
    [Arguments("Float", "max(1.5)")]
    [Arguments("Double", "max(1000000000000000000000000000000000000000)")]
    [Arguments("Double", "range(min = .5, max = 2)")]
    public async Task Bound_within_the_range_of_the_type_is_accepted(string type, string constraint)
    {
        await Assert.That(Report(type, constraint)).IsEmpty();
    }

    [Test]
    [Arguments("Date", "min(\"2024-13-01\")")]
    [Arguments("Date", "max(5)")]
    [Arguments("Date", "range(\"2024-01-01\", \"10:00\")")]
    [Arguments("Date", "max_exclusive(\"2024-01-01T00:00:00\")")]
    [Arguments("Date", "one_of(\"2024-01-01\", \"tomorrow\")")]
    [Arguments("Date", "check (x > 5)")]
    [Arguments("Date", "check (x != \"tomorrow\")")]
    [Arguments("Time", "min(\"25:00\")")]
    [Arguments("Time", "max(12)")]
    [Arguments("Time", "range(\"08:00\", \"2024-01-01\")")]
    [Arguments("Time", "check (x != \"noon\")")]
    public async Task Literal_that_is_not_a_date_or_a_time_is_refused(
        string type,
        string constraint
    )
    {
        await Assert.That(Report(type, constraint)).IsEquivalentTo(["ORM058"]);
    }

    [Test]
    [Arguments("Date", "min(\"2024-01-31\")", "DATE '2024-01-31'")]
    [Arguments("Date", "check (x > \"2024-01-31\")", "DATE '2024-01-31'")]
    [Arguments("Time", "min(\"08:00\")", "TIME '08:00:00'")]
    [Arguments("Time", "max(\"18:00:00.1234567\")", "TIME '18:00:00.123456'")]
    [Arguments("Time", "one_of(\"08:30\")", "TIME '08:30:00'")]
    [Arguments("Time", "check (x > \"08:00\")", "TIME '08:00:00'")]
    public async Task Bound_is_written_as_a_literal_of_the_type(
        string type,
        string constraint,
        string literal
    )
    {
        var generated = string.Join("\n", Run(type, constraint).GeneratedTrees);

        await Assert.That(generated).Contains(literal);
    }

    private static List<string> Report(string type, string constraint) =>
        [.. Run(type, constraint).Diagnostics.Select(x => x.Id)];

    private static GeneratorDriverRunResult Run(string type, string constraint)
    {
        var goql = $$"""
            module app;

            entity T {
              id: Int { constraint primary; }
              x: {{type}} { constraint {{constraint}}; }
            }
            """;

        return GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", goql))
            .RunGenerators(CSharpCompilation.Create("Test"), CancellationToken.None)
            .GetRunResult();
    }
}
