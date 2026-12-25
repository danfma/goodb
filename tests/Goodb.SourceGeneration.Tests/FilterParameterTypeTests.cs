using System.Globalization;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// A filter takes a parameter that compares with the member on both databases; ParameterTypeConformanceTests holds
/// the pairs against them.
/// </summary>
public sealed class FilterParameterTypeTests
{
    private const string Schema = """
        module app;

        entity Owner {
          @primary id: Int;
          name: String;
        }

        entity A {
          @primary id: Int;
          n: Int; s: String; b: Bool; u: Uuid; day: Date; at: DateTime; data: Json;
          price: Decimal; ratio: Double; initial: Char; owner: Owner;
        }

        """;

    [Test]
    [Arguments("query q(x: String) { from a in A where a.n == x select a }")]
    [Arguments("query q(x: String) { from a in A where a.n == (x) select a }")]
    [Arguments("query q(x: Char) { from a in A where a.data == x select a }")]
    [Arguments("query q(x: Char) { from a in A where x != a.data select a }")]
    [Arguments("query q(x: Char) { from a in A where a.data == (x) select a }")]
    [Arguments("query q(x: Double) { from a in A where a.price == x select a }")]
    [Arguments("query q(x: Float) { from a in A where a.price < x select a }")]
    [Arguments("query q(x: Decimal) { from a in A where a.ratio == x select a }")]
    [Arguments("query q(x: optional String) { from a in A where a.n == x when x select a }")]
    [Arguments("query q(x: Int) { from a in A where a.s > x select a }")]
    [Arguments("query q(x: Int) { from a in A where a.b != x select a }")]
    [Arguments("query q(x: String) { from a in A where a.u == x select a }")]
    [Arguments("query q(x: DateTime) { from a in A where a.day == x select a }")]
    [Arguments("query q(x: Date) { from a in A where a.at < x select a }")]
    [Arguments("query q(x: Int) { from a in A where a.data == x select a }")]
    [Arguments("query q(x: Int) { from a in A where a.owner.name == x select a }")]
    [Arguments("mutation m(x: String) { delete A a where a.n == x }")]
    [Arguments("mutation m(x: String) { update A a where a.n == x set { a.n = 1 } }")]
    [Arguments(
        "mutation m(x: String) { with o = (delete A a where a.n == x) insert Owner w { w.id = o w.name = x } }"
    )]
    public async Task A_parameter_that_does_not_compare_is_refused(string unit)
    {
        var diagnostics = Diagnostics(unit);

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM058"]);
        await Assert
            .That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains("parameter 'x'");
    }

    [Test]
    [Arguments("query q(x: Long) { from a in A where a.n == x select a }")]
    [Arguments("query q(x: Decimal) { from a in A where a.n < x select a }")]
    [Arguments("query q(x: Json) { from a in A where a.s == x select a }")]
    [Arguments("query q(x: String) { from a in A where a.data == x select a }")]
    [Arguments("query q(x: String) { from a in A where a.data == (x) select a }")]
    [Arguments("query q(x: String) { from a in A where ((x)) != a.data select a }")]
    [Arguments("query q(x: Json) { from a in A where a.s == (x) select a }")]
    [Arguments("query q(x: Json) { from a in A where a.initial == x select a }")]
    [Arguments("query q(x: Byte) { from a in A where a.owner.id >= x select a }")]
    public async Task A_parameter_that_compares_is_accepted(string unit)
    {
        await Assert.That(Diagnostics(unit)).IsEmpty();
    }

    private static System.Collections.Immutable.ImmutableArray<Microsoft.CodeAnalysis.Diagnostic> Diagnostics(
        string unit
    ) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", Schema + unit))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult()
            .Diagnostics;
}
