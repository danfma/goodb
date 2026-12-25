using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A constraint takes the arguments it needs, of the member's type, or the build refuses it.</summary>
public sealed class ConstraintArgumentTests
{
    [Test]
    [Arguments("Int", "min(-5)", ">= -5")]
    [Arguments("Int", "max(-5)", "<= -5")]
    [Arguments("Int", "range(min = -5, max = -1)", ">= -5 AND \"v\" <= -1")]
    [Arguments("Int", "range(-5, 5)", ">= -5 AND \"v\" <= 5")]
    [Arguments("Int", "one_of(-1, -2)", "IN (-1, -2)")]
    [Arguments("Double", "min_exclusive(-0.5)", "> -0.5")]
    [Arguments("Decimal", "max_exclusive(-1.25)", "< ")]
    [Arguments("Bool", "one_of(true)", "IN (true)")]
    public async Task Negative_and_valid_arguments_reach_the_DDL(
        string type,
        string constraint,
        string expected
    )
    {
        var result = Run(Member(type, constraint));

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert
            .That(string.Concat(result.GeneratedTrees.Select(x => x.ToString())))
            .Contains(expected.Replace("\"", "\\\""));
    }

    [Test]
    [Arguments(
        "scalar Balance extending Int { constraint min(-3); }\nentity B { id: Int { constraint primary; } v: Balance; }"
    )]
    public async Task Scalar_takes_a_negative_bound(string declarations)
    {
        var result = Run("module app;\n" + declarations);

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    [Arguments("Int", "min(\"2024-01-01\")", "ORM058")]
    [Arguments("Int", "max(abc)", "ORM058")]
    [Arguments("Int", "one_of(\"a\")", "ORM058")]
    [Arguments("String", "one_of(1)", "ORM058")]
    [Arguments("Bool", "one_of(1)", "ORM058")]
    [Arguments("Json", "one_of(\"a\")", "ORM058")]
    [Arguments("Int", "range(\"2024-01-01\")", "ORM118")]
    [Arguments("Date", "range(\"2024-01-01\")", "ORM118")]
    [Arguments("Int", "range", "ORM118")]
    [Arguments("Int", "range(1, 2, 3)", "ORM118")]
    [Arguments("Int", "range(min = 1, 2)", "ORM118")]
    [Arguments("Int", "range(min = 1, min = 2)", "ORM118")]
    [Arguments("Int", "min", "ORM118")]
    [Arguments("Int", "min(1, 2)", "ORM118")]
    [Arguments("Int", "min(foo = 3)", "ORM118")]
    [Arguments("Int", "one_of", "ORM118")]
    [Arguments("String", "max_length(\"x\")", "ORM118")]
    [Arguments("String", "min_length(-1)", "ORM118")]
    [Arguments("String", "length(1.5)", "ORM118")]
    [Arguments("String", "max_length", "ORM118")]
    [Arguments("String", "regex", "ORM118")]
    [Arguments("String", "regex(5)", "ORM118")]
    [Arguments("Int", "unique(3)", "ORM118")]
    [Arguments("Int", "check", "ORM001")]
    public async Task Wrong_arguments_are_refused(string type, string constraint, string id)
    {
        await AssertRefused(Member(type, constraint), id);
    }

    [Test]
    [Arguments("constraint min(5) on (n);", "ORM036")]
    [Arguments("constraint min(5);", "ORM036")]
    [Arguments("constraint max_length(5) on (n);", "ORM036")]
    [Arguments("constraint one_of(1) on (n);", "ORM036")]
    [Arguments("constraint concurrency on (n);", "ORM036")]
    [Arguments("constraint unique;", "ORM036")]
    [Arguments("constraint primary;", "ORM036")]
    [Arguments("constraint unique(1) on (n);", "ORM118")]
    public async Task Constraint_of_the_entity_that_would_be_ignored_is_refused(
        string constraint,
        string id
    )
    {
        var goql =
            $"module app;\nentity A {{ id: Int {{ constraint primary; }} n: Int; {constraint} }}";

        await AssertRefused(goql, id);
    }

    private static string Member(string type, string constraint) =>
        $"module app;\nentity A {{ id: Int {{ constraint primary; }} v: {type} {{ constraint {constraint}; }} }}";

    private static async Task AssertRefused(string goql, string id)
    {
        var diagnostics = Run(goql).Diagnostics;

        await Assert
            .That(diagnostics.Select(x => x.Id))
            .IsEquivalentTo([id])
            .Because(
                string.Join(
                    " | ",
                    diagnostics.Select(x => x.GetMessage(CultureInfo.InvariantCulture))
                )
            );
    }

    private static GeneratorDriverRunResult Run(string goql) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", goql))
            .RunGenerators(CSharpCompilation.Create("Test"))
            .GetRunResult();
}
