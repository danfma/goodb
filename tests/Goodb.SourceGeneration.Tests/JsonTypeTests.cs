using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>The columns, casts and diagnostics of the two JSON types (020).</summary>
public sealed class JsonTypeTests
{
    [Test]
    public async Task Each_type_has_its_own_column_and_cast()
    {
        var generated = Generate(
            """
            mutation create(id: Uuid, data: Json, raw: JsonText) {
              insert Doc d { d.id = id d.data = data d.raw = raw }
            }
            query by_data(data: Json) { from d in Doc where d.data == data select d }
            """
        );

        await Assert.That(generated).Contains("\"data\" jsonb NOT NULL, \"raw\" json NOT NULL");
        await Assert.That(generated).Contains("\"data\" TEXT NOT NULL, \"raw\" TEXT NOT NULL");
        await Assert.That(generated).Contains("VALUES ($1, $2::jsonb, $3::json)");
        await Assert.That(generated).Contains("VALUES (@p1, @p2, @p3)");
        await Assert.That(generated).Contains("WHERE \"data\" = $1::jsonb");
    }

    [Test]
    [Arguments("query q(v: JsonText) { from d in Doc where d.raw == v select d }")]
    [Arguments("query q(v: JsonText) { from n in Note where n.doc.raw == v select n }")]
    [Arguments("query q() { from d in Doc order by d.raw ascending select d }")]
    [Arguments("query q(v: Json) { from d in Doc where d.data > v select d }")]
    [Arguments("query q() { from d in Doc order by d.data ascending select d }")]
    [Arguments("mutation m(v: JsonText) { delete Doc d where d.raw != v }")]
    public async Task Comparison_the_type_lacks_reports_ORM041(string unit)
    {
        await Assert.That(DiagnosticIds(unit)).IsEquivalentTo(["ORM041"]);
    }

    [Test]
    [Arguments("raw: JsonText { constraint unique; }")]
    [Arguments("raw: JsonText { constraint one_of(\"1\", \"2\"); }")]
    [Arguments("raw: JsonText; constraint unique on (id, raw);")]
    [Arguments("raw: JsonText { constraint check (raw != \"\"); }")]
    [Arguments("raw: JsonText; constraint check (raw != \"\");")]
    [Arguments("data: Json; constraint check ((data) < \"{}\");")]
    [Arguments("data: Json; constraint check (\"{}\" >= data);")]
    [Arguments("data: Json { constraint concurrency; }")]
    public async Task Constraint_the_type_does_not_support_reports_ORM030(string members)
    {
        var ids = DiagnosticIds($"entity Bad {{ id: Uuid {{ constraint primary; }} {members} }}");

        await Assert.That(ids).IsEquivalentTo(["ORM030"]);
    }

    [Test]
    public async Task A_Json_primary_key_reports_ORM030()
    {
        var ids = DiagnosticIds("entity Bad { data: Json { constraint primary; } }");

        await Assert.That(ids).IsEquivalentTo(["ORM030"]);
    }

    [Test]
    public async Task Json_supports_the_constraints_that_only_need_equality()
    {
        var ids = DiagnosticIds(
            """
            entity Good {
              id: Uuid { constraint primary; }
              size: Int;
              data: Json { constraint unique; }
              constraint check (size > 0 && data != "{}");
            }
            """
        );

        await Assert.That(ids).IsEmpty();
    }

    private static string Generate(string units) =>
        string.Join("\n", Run(units).GeneratedTrees.Select(x => x.ToString()));

    private static string[] DiagnosticIds(string units) =>
        [.. Run(units).Diagnostics.Select(x => x.Id)];

    private static Microsoft.CodeAnalysis.GeneratorDriverRunResult Run(string units)
    {
        var source = $$"""
            module app;

            entity Doc { id: Uuid { constraint primary; } data: Json; raw: JsonText; }
            entity Note { id: Uuid { constraint primary; } doc: Doc; }

            {{units}}
            """;

        return GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", source))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
    }
}
