using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// The generator recurses over what is nested, and a stack overflow takes the compiler down, so nesting has a limit.
/// The depths here are past it, and small enough not to overflow when there is none.
/// </summary>
public sealed class NestingLimitTests
{
    private const string Schema =
        "module app;\nentity A { id: Int { constraint primary; } next: A?; }\n";

    [Test]
    [Arguments("(", ")")]
    [Arguments("-", "")]
    [Arguments("!(", ")")]
    public async Task A_check_nested_too_deeply_is_reported(string open, string close)
    {
        var expression =
            Repeated(open, 300) + (open == "-" ? "id > 0" : "id > 0" + Repeated(close, 300));

        var result = Run(
            $"module app;\nentity A {{ id: Int {{ constraint primary; }} constraint check ({expression}); }}"
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM132"]);
    }

    [Test]
    public async Task A_check_nested_within_the_limit_is_accepted()
    {
        var result = Run(
            "module app;\nentity A { id: Int { constraint primary; } constraint check ("
                + Repeated("(", 50)
                + "id > 0"
                + Repeated(")", 50)
                + "); }"
        );

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task A_shape_nested_too_deeply_is_reported()
    {
        var result = Run(
            Schema
                + "query q() { from A x select x "
                + Repeated("{ next: ", 40)
                + "{ id }"
                + Repeated("}", 40)
                + " }"
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM001"]);
    }

    [Test]
    public async Task A_member_path_too_long_is_reported()
    {
        var result = Run(
            Schema
                + "query q(n: Int) { from A x where x."
                + Repeated("next.", 40)
                + "id == n select x }"
        );

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM001"]);
    }

    // Arrays are all that nests in the JSON of a literal, and any depth of them is read.
    [Test]
    public async Task A_deeply_nested_json_literal_is_read()
    {
        var result = Run(
            "module app;\nentity A { id: Int { constraint primary; } j: Json; }\n"
                + "mutation m() { insert A a { a.id = 1 a.j = \""
                + Repeated("[", 200_000)
                + Repeated("]", 200_000)
                + "\" } }"
        );

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    private static string Repeated(string text, int count) =>
        string.Concat(Enumerable.Repeat(text, count));

    private static GeneratorDriverRunResult Run(string source) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", source))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
}
