using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>The numbers a mutation may assign to a member.</summary>
public sealed class NumberLiteralTests
{
    private const string Schema = """
        module app;

        entity T {
          id: Int { constraint primary; }
          b: Byte?;
          h: Short?;
          n: Int?;
          l: Long?;
          f: Float?;
          g: Double?;
          m: Decimal?;
          s: String?;
        }
        """;

    [Test]
    [Arguments("b", "256")]
    [Arguments("b", "-1")]
    [Arguments("h", "32768")]
    [Arguments("h", "-32769")]
    [Arguments("n", "2147483648")]
    [Arguments("n", "-2147483649")]
    [Arguments("l", "9223372036854775808")]
    [Arguments("l", "-9223372036854775809")]
    [Arguments("f", "1000000000000000000000000000000000000000")]
    [Arguments("f", "-1000000000000000000000000000000000000000")]
    [Arguments("s", "-1")]
    public async Task Number_that_is_not_of_the_type_is_refused(string member, string literal)
    {
        await Assert.That(Report(Unit(member, literal))).IsEquivalentTo(["ORM058"]);
    }

    [Test]
    [Arguments("f", "100000000000000000000")]
    [Arguments("g", "100000000000000000000000000000000000000000")]
    [Arguments("b", "-0")]
    [Arguments("h", "-32768")]
    [Arguments("n", "-2147483648")]
    [Arguments("n", "-5")]
    [Arguments("l", "-9223372036854775808")]
    [Arguments("f", "-1.5")]
    [Arguments("g", "-.5")]
    [Arguments("m", "-12.5")]
    // A value is an expression, so two signs are two negations.
    [Arguments("n", "--1")]
    public async Task Number_of_the_type_compiles(string member, string literal)
    {
        var goql = Unit(member, literal);

        await Assert.That(Report(goql)).IsEmpty();
        await Assert.That(GeneratedCodeCompilation.Errors(goql, "")).IsEmpty();
    }

    [Test]
    [Arguments("-", "ORM001")]
    [Arguments("- \"1\"", "ORM065")]
    public async Task Minus_without_a_number_is_refused(string literal, string expected)
    {
        await Assert.That(Report(Unit("n", literal))).IsEquivalentTo([expected]);
    }

    private static string Unit(string member, string literal) =>
        $"{Schema}\nmutation m() {{ insert T t {{ t.id = 1 t.{member} = {literal} }} }}";

    private static List<string> Report(string goql) =>
        [
            .. GeneratorTestHarness
                .CreateDriver(new TestAdditionalText("schema/app.goql", goql))
                .RunGenerators(CSharpCompilation.Create("Test"), CancellationToken.None)
                .GetRunResult()
                .Diagnostics.Select(x => x.Id),
        ];
}
