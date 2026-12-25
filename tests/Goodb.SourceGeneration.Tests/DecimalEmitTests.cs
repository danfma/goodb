using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A <c>Decimal</c> is never a <c>double</c> on its way, and SQLite compares it by its value.</summary>
public sealed class DecimalEmitTests
{
    private const string Schema = """
        module app;

        entity Item { id: Int { constraint primary; } price: Decimal; name: String; }

        """;

    [Test]
    [Arguments("1.50", "__writer.Write(2, 1.50m);")]
    [Arguments("7", "__writer.Write(2, 7m);")]
    [Arguments("\"-2.5\"", "__writer.Write(2, -2.5m);")]
    public async Task Literal_is_bound_as_a_decimal(string literal, string bind)
    {
        var result = Run(
            $"mutation m(id: Int) {{ insert Item i {{ i.id = id i.price = {literal} i.name = \"x\" }} }}"
        );

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(Generated(result)).Contains(bind);
    }

    [Test]
    [Arguments("\"ten\"")]
    [Arguments("999999999999999999999999999999")]
    public async Task Literal_that_is_not_a_decimal_reports_ORM047(string literal)
    {
        var result = Run(
            $"mutation m(id: Int) {{ insert Item i {{ i.id = id i.price = {literal} i.name = \"x\" }} }}"
        );

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM047"]);
    }

    [Test]
    public async Task Optional_filter_and_order_name_the_collation_on_SQLite_only()
    {
        var result = Run(
            "query q(price: optional Decimal) { from Item i where i.price > price order by i.price asc select i }"
        );

        var generated = Generated(result);

        await Assert.That(generated).Contains("var __collateDecimal =");
        await Assert.That(generated).Contains(" COLLATE goodb_decimal");

        await Assert
            .That(generated)
            .Contains("__sql.Append(\" ORDER BY \\\"price\\\"\" + __collateDecimal + \" ASC\");");
    }

    private static string Generated(GeneratorDriverRunResult result) =>
        string.Concat(result.GeneratedTrees.Select(x => x.ToString()));

    private static GeneratorDriverRunResult Run(string unit) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", Schema + unit))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
}
