using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>The parameters and <c>with</c> bindings of a unit share one scope, so each name is declared once.</summary>
public sealed class RepeatedUnitNameTests
{
    private const string Schema = """
        module app;

        entity A {
          id: Int { constraint primary; }
          name: String;
        }

        entity B {
          id: Int { constraint primary; }
          owner: A;
        }

        """;

    [Test]
    [Arguments(
        "query q(x: Int, x: Int) { from a in A where a.id == x select a }",
        "x",
        "a parameter"
    )]
    [Arguments("query q(x: Int, x: String) { from a in A select a }", "x", "a parameter")]
    [Arguments("mutation m(x: Int, x: Int) { delete A a where a.id == x }", "x", "a parameter")]
    [Arguments(
        "mutation m(k: String) { with k = (insert A a { a.id = 1 a.name = k }) insert B b { b.id = 1 b.owner = k } }",
        "k",
        "a parameter"
    )]
    [Arguments(
        "mutation m() { with k = (insert A a { a.id = 1 a.name = \"a\" }) with k = (insert A a { a.id = 2 a.name = \"b\" }) insert B b { b.id = 1 b.owner = k } }",
        "k",
        "a binding"
    )]
    public async Task The_second_declaration_of_a_name_is_reported(
        string unit,
        string name,
        string first
    )
    {
        var diagnostics = Diagnostics(unit);

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM130"]);
        await Assert
            .That(diagnostics[0].GetMessage(System.Globalization.CultureInfo.InvariantCulture))
            .Contains($"'{name}' is already {first}");

        // The column of the second declaration.
        var second =
            first == "a binding"
                ? unit.LastIndexOf($"with {name} ", StringComparison.Ordinal) + "with ".Length
            : unit.Contains($"with {name} ", StringComparison.Ordinal)
                ? unit.IndexOf($"with {name} ", StringComparison.Ordinal) + "with ".Length
            : unit.LastIndexOf($"{name}: ", StringComparison.Ordinal);

        await Assert
            .That(diagnostics[0].Location.GetLineSpan().StartLinePosition.Character)
            .IsEqualTo(second);
    }

    [Test]
    public async Task Names_that_differ_in_case_compile()
    {
        var errors = GeneratedCodeCompilation.Errors(
            Schema
                + "query q(x: Int, X: Int) { from a in A where a.id == x && a.id == X select a }",
            string.Empty
        );

        await Assert.That(errors).IsEmpty();
    }

    private static System.Collections.Immutable.ImmutableArray<Diagnostic> Diagnostics(
        string unit
    ) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", Schema + unit))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult()
            .Diagnostics;
}
