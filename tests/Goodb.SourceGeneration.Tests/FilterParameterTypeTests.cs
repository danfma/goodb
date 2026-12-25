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
          id: Int { constraint primary; }
          name: String;
        }

        entity A {
          id: Int { constraint primary; }
          n: Int; s: String; b: Bool; u: Uuid; day: Date; at: DateTime; data: Json;
          owner: Owner;
        }

        """;

    [Test]
    [Arguments("query q(x: String) { from A a where a.n == x select a }")]
    [Arguments("query q(x: optional String) { from A a where a.n == x select a }")]
    [Arguments("query q(x: Int) { from A a where a.s > x select a }")]
    [Arguments("query q(x: Int) { from A a where a.b != x select a }")]
    [Arguments("query q(x: String) { from A a where a.u == x select a }")]
    [Arguments("query q(x: DateTime) { from A a where a.day == x select a }")]
    [Arguments("query q(x: Date) { from A a where a.at < x select a }")]
    [Arguments("query q(x: Int) { from A a where a.data == x select a }")]
    [Arguments("query q(x: Int) { from A a where a.owner.name == x select a }")]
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
    [Arguments("query q(x: Long) { from A a where a.n == x select a }")]
    [Arguments("query q(x: Decimal) { from A a where a.n < x select a }")]
    [Arguments("query q(x: Json) { from A a where a.s == x select a }")]
    [Arguments("query q(x: String) { from A a where a.data == x select a }")]
    [Arguments("query q(x: Byte) { from A a where a.owner.id >= x select a }")]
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
