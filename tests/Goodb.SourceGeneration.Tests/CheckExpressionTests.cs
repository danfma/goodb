using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// The text a <c>check</c> puts in the database (016, FR-008, SC-004): the expected strings were taken from the
/// generator before the expression tree, so a difference here would be a new migration for an unchanged schema.
/// </summary>
public sealed class CheckExpressionTests
{
    [Test]
    [Arguments("a <= b", "\"a\" <= \"b\"")]
    [Arguments("a >= 0", "\"a\" >= 0")]
    [Arguments("a > -1", "\"a\" > - 1")]
    [Arguments("price > .5", "\"price\" > .5")]
    [Arguments("a == b", "\"a\" = \"b\"")]
    [Arguments("a != b", "\"a\" <> \"b\"")]
    [Arguments(
        "(a < b) && (b < 10 || a == 1)",
        "( \"a\" < \"b\" ) AND ( \"b\" < 10 OR \"a\" = 1 )"
    )]
    [Arguments("a < b || a > 3 && b > 4", "\"a\" < \"b\" OR \"a\" > 3 AND \"b\" > 4")]
    [Arguments("!(a == b)", "NOT ( \"a\" = \"b\" )")]
    [Arguments("!done || a > 0", "NOT \"done\" OR \"a\" > 0")]
    [Arguments("name != \"o'neil\"", "\"name\" <> 'o''neil'")]
    [Arguments("name != \"a\\b\"", "\"name\" <> 'a\\b'")]
    [Arguments("day >= \"2020-01-01\"", "\"day\" >= '2020-01-01'")]
    [Arguments(
        "at >= \"2020-01-01T00:00:00Z\"",
        "\"at\" >= TIMESTAMP WITH TIME ZONE '2020-01-01 00:00:00.000000+00'"
    )]
    [Arguments("a + b * 2 > -a % 3", "\"a\" + \"b\" * 2 > - \"a\" % 3")]
    [Arguments("(a & 1) == 0 || a | b > ~b", "( \"a\" & 1 ) = 0 OR \"a\" | \"b\" > ~ \"b\"")]
    // A '+' is not written: before a column it would take away the type SQLite compares it by.
    [Arguments("+a > 0 && ~a + 1 < 0", "\"a\" > 0 AND ( ~ \"a\" ) + 1 < 0")]
    [Arguments("~a + big < 0", "( ~ \"a\" ) + \"big\" < 0")]
    [Arguments("a in [1, 2]", "\"a\" IN ( 1 , 2 )")]
    [Arguments("name not in [\"x\"]", "\"name\" NOT IN ( 'x' )")]
    public async Task The_definition_is_written_as_before(string expression, string sql)
    {
        var result = Run(expression);

        await Assert.That(result.Diagnostics).IsEmpty();

        await Assert
            .That(string.Concat(result.GeneratedTrees.Select(x => x.ToString())))
            .Contains($"CHECK ({sql})");
    }

    [Test]
    [Arguments("a == null")]
    [Arguments("a = b")]
    [Arguments("!a == b")]
    [Arguments("a == x")]
    [Arguments("other.a > 0")]
    [Arguments("a == \"one\"")]
    public async Task A_check_follows_the_rules_of_where(string expression)
    {
        await Assert.That(Run(expression).Diagnostics).IsNotEmpty();
    }

    private static Microsoft.CodeAnalysis.GeneratorDriverRunResult Run(string expression)
    {
        var source = $$"""
            module app;

            abstract entity Base {
              id: Uuid @primary;
              a: Int;
              b: Int;
              big: Long;
              price: Decimal;
              name: String;
              done: Bool;
              at: DateTime;
              day: Date;
            }

            entity Sample extending Base {
              rules {
                check({{expression}});
              }
            }
            """;

        return GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", source))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
    }
}
