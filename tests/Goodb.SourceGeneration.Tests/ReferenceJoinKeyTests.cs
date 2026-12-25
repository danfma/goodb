using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A join needs a key of one column: without it the unit is a build error, not a crash of the generator.</summary>
public sealed class ReferenceJoinKeyTests
{
    private static readonly string[] MissingKey = ["ORM098"];

    private const string SeveralColumns =
        "entity Target { a: Int; b: Int; name: String; constraint primary on (a, b); }";

    private const string SeveralMembers =
        "entity Target { a: Int { constraint primary; } b: Int { constraint primary; } name: String; }";

    private const string NoKey = "entity Target { name: String; }";

    private const string Owner = "entity Owner { id: Int { constraint primary; } target: Target; }";

    [Test]
    [Arguments(SeveralColumns)]
    [Arguments(SeveralMembers)]
    [Arguments(NoKey)]
    public async Task A_filter_through_a_reference_needs_a_single_column_key(string target)
    {
        var diagnostics = Diagnose(
            target,
            "query q(@n: String) { from o in Owner where o.target.name == @n select o }"
        );

        await Assert.That(diagnostics).IsEquivalentTo(MissingKey);
    }

    [Test]
    [Arguments("query q() { from o in Owner select { n = o.target.name } }")]
    [Arguments("query q() { from o in Owner select o { id, target: { name } } }")]
    public async Task A_selection_through_a_reference_needs_a_single_column_key(string query)
    {
        var diagnostics = Diagnose(SeveralColumns, query);

        await Assert.That(diagnostics).IsEquivalentTo(MissingKey);
    }

    [Test]
    [Arguments("query q() { from o in Owner order by o.target.name select o }")]
    [Arguments("mutation m() { update Owner o where o.target.name == \"x\" set { o.id = 1 } }")]
    [Arguments("mutation m() { delete Owner o where o.target.name == \"x\" }")]
    public async Task An_order_or_a_write_through_a_reference_needs_a_single_column_key(string unit)
    {
        var diagnostics = Diagnose(SeveralColumns, unit);

        await Assert.That(diagnostics).IsEquivalentTo(MissingKey);
    }

    [Test]
    public async Task A_collection_needs_a_single_column_key_of_its_owner()
    {
        var diagnostics = Diagnose(
            "entity Target { a: Int; b: Int; owners: Set<Owner>; constraint primary on (a, b); }",
            "query q() { from t in Target select t { a, owners: { id } } }"
        );

        await Assert.That(diagnostics).IsEquivalentTo(MissingKey);
    }

    private static string[] Diagnose(string target, string query)
    {
        var driver = GeneratorTestHarness.CreateDriver(
            new TestAdditionalText("app.goql", $"module app;\n{target}\n{Owner}\n{query}")
        );

        var result = driver
            .RunGenerators(CSharpCompilation.Create("reference_keys"))
            .GetRunResult();

        return
        [
            .. result
                .Diagnostics.Concat(
                    result.Results.Where(x => x.Exception is not null).Select(Crash)
                )
                .Where(x => x.Severity == DiagnosticSeverity.Error || x.Id == "CS8785")
                .Select(x => x.Id),
        ];
    }

    private static Diagnostic Crash(GeneratorRunResult result) =>
        Diagnostic.Create(
            "CS8785",
            "Generator",
            result.Exception!.Message,
            DiagnosticSeverity.Error,
            DiagnosticSeverity.Error,
            isEnabledByDefault: true,
            warningLevel: 0
        );
}
