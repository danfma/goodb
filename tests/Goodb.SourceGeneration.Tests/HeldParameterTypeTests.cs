using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// A parameter is held to the type it meets wherever an expression or an assignment takes one, as it is in a filter.
/// HeldParameterConformanceTests stores and compares the accepted ones on both databases.
/// </summary>
public sealed class HeldParameterTypeTests
{
    private const string Schema = """
        module app;

        entity Owner {
          id: Int { constraint primary; }
          name: String;
        }

        entity A {
          id: Int { constraint primary; }
          n: Int; s: String; price: Decimal; ratio: Double; data: Json; owner: Owner;
        }

        """;

    private const string Insert =
        "insert A a { a.id = 1 a.n = 1 a.s = \"a\" a.price = 1.5 a.ratio = 1.5 a.data = \"1\" a.owner = 1 }";

    [Test]
    // order by
    [Arguments("query q(x: String) { from a in A order by a.n == x ? 0 : 1 select a }", "ORM058")]
    [Arguments(
        "query q(x: Double) { from a in A order by a.price == x ? 0 : 1 select a }",
        "ORM058"
    )]
    [Arguments("query q(x: String) { from a in A order by a.n + x select a }", "ORM065")]
    [Arguments("query q(x: Double) { from a in A order by a.price * x select a }", "ORM065")]
    [Arguments(
        "query q(x: Int) { from a in A order by a.s.Contains(x) ? 0 : 1 select a }",
        "ORM065"
    )]
    // skip and take
    [Arguments("query q(x: String) { from a in A order by a.id take x select a }", "ORM065")]
    [Arguments("query q(x: Double) { from a in A order by a.id skip x select a }", "ORM065")]
    [Arguments("query q(x: Decimal) { from a in A order by a.id take x select a }", "ORM065")]
    // arithmetic
    [Arguments("query q(x: String) { from a in A where a.n + x > 0 select a }", "ORM065")]
    [Arguments("query q(x: Double) { from a in A select { t = a.price + x } }", "ORM065")]
    [Arguments("query q(x: String) { from a in A where a.n * 2 == x select a }", "ORM065")]
    [Arguments(
        "mutation m(x: Long) { update A a where a.id == 1 set { a.n = a.n + x } }",
        "ORM065"
    )]
    [Arguments("mutation m(x: Long) { update A a where a.id == 1 set { a.n += x } }", "ORM065")]
    [Arguments("mutation m(x: Int) { update A a where a.id == 1 set { a.s = a.s + x } }", "ORM065")]
    // on conflict ... update
    [Arguments("mutation m(x: String) { # on conflict (a.id) update { a.n = x } }", "ORM058")]
    [Arguments("mutation m(x: Long) { # on conflict (a.id) update { a.n = x } }", "ORM058")]
    [Arguments("mutation m(x: Int) { # on conflict (a.id) update { a.s = x } }", "ORM058")]
    [Arguments("mutation m(x: String) { # on conflict (a.id) update { a.owner = x } }", "ORM058")]
    [Arguments("mutation m(x: Long) { # on conflict (a.id) update { a.n += x } }", "ORM065")]
    [Arguments("mutation m(x: Long) { # on conflict (a.id) update { a.n = a.n + x } }", "ORM065")]
    [Arguments(
        "mutation m(x: String) { # on conflict (a.id) update { a.n = a.n == x ? 1 : 2 } }",
        "ORM058"
    )]
    // text functions
    [Arguments("query q(x: Int) { from a in A where a.s.Contains(x) select a }", "ORM065")]
    [Arguments("query q(x: Json) { from a in A where a.s.StartsWith(x) select a }", "ORM065")]
    [Arguments("query q(x: Int) { from a in A where x.ToLower() == a.s select a }", "ORM065")]
    [Arguments("query q(x: Int) { from a in A where a.n == x.Length select a }", "ORM065")]
    [Arguments("query q(x: String) { from a in A where a.s.Length == x select a }", "ORM065")]
    [Arguments("query q(x: Int) { from a in A where a.s.Trim() == x select a }", "ORM065")]
    // A document is read as text where it is compared with a member, not with what is computed from one.
    [Arguments("query q(x: Json) { from a in A where a.s.Trim() == x select a }", "ORM065")]
    public async Task A_parameter_of_another_type_is_refused(string unit, string id)
    {
        var diagnostics = Diagnostics(unit);

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo([id]);
    }

    [Test]
    [Arguments("query q(x: Long) { from a in A order by a.n == x ? 0 : 1, a.n + x select a }")]
    [Arguments("query q(x: Byte, y: Short) { from a in A order by a.id skip x take y select a }")]
    [Arguments("query q(x: Decimal) { from a in A where a.price + 1 > x select a }")]
    [Arguments("mutation m(x: Short) { # on conflict (a.id) update { a.n = x } }")]
    [Arguments("mutation m(x: Short) { # on conflict (a.id) update { a.n += x } }")]
    [Arguments("query q(x: Char) { from a in A where a.s.Contains(x) select a }")]
    public async Task A_parameter_of_the_type_it_meets_is_accepted(string unit)
    {
        await Assert
            .That(
                Diagnostics(unit)
                    .Where(x => x.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            )
            .IsEmpty();
        await Assert
            .That(GeneratedCodeCompilation.Errors(Schema + Written(unit), string.Empty))
            .IsEmpty();
    }

    // '#' stands for the insert that an upsert starts with.
    private static string Written(string unit) => unit.Replace("#", Insert);

    private static System.Collections.Immutable.ImmutableArray<Microsoft.CodeAnalysis.Diagnostic> Diagnostics(
        string unit
    ) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", Schema + Written(unit)))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult()
            .Diagnostics;
}
