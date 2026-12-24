using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>An entity name means the entity of the module that uses it, never one picked among namesakes.</summary>
public sealed class ModuleScopeTests
{
    private const string Sales = """
        module sales;

        entity Customer { id: Int { constraint primary; } name: String; }
        entity Order { id: Int { constraint primary; } customer: Customer; }

        query sales_customers() { from c in Customer select c }
        mutation delete_sales_customer(@id: Int) { delete Customer c where c.id == @id }
        """;

    private const string Crm = """
        module crm;

        entity Customer { id: Uuid { constraint primary; } name: String; }
        entity Order { id: Uuid { constraint primary; } customer: Customer; }
        """;

    [Test]
    public async Task Unit_resolves_the_entity_of_its_own_module_in_any_file_order()
    {
        foreach (var files in new[] { new[] { Sales, Crm }, [Crm, Sales] })
        {
            var result = Run(files);

            await Assert.That(result.Diagnostics).IsEmpty();

            var generated = Generated(result);

            await Assert.That(generated).Contains("FROM \"sales\".\"customer\"");
            await Assert.That(generated).Contains("DELETE FROM \"sales\".\"customer\"");
            await Assert.That(generated).DoesNotContain("DELETE FROM \"crm\"");
        }
    }

    [Test]
    public async Task Snapshot_types_a_foreign_key_by_the_entity_of_its_own_module()
    {
        var snapshot = Run(Sales, Crm)
            .Results[0]
            .GeneratedSources.Single(x => x.HintName == "__GoodbSchemaSnapshot.g.cs")
            .SourceText.ToString();

        var crm = snapshot.IndexOf("\"crm\", \"order\"", StringComparison.Ordinal);
        var sales = snapshot.IndexOf("\"sales\", \"order\"", StringComparison.Ordinal);

        await Assert.That(snapshot[crm..sales]).Contains("new(\"customer_id\", \"Uuid\"");
        await Assert.That(snapshot[sales..]).Contains("new(\"customer_id\", \"Int\"");
    }

    [Test]
    [Arguments("query q() { from c in Customer select c }")]
    [Arguments("mutation q(@name: String) { delete Customer c where c.name == @name }")]
    [Arguments(
        "mutation q(@name: String) { with c = (insert Customer x { x.name = @name }) delete Ticket t where t.id == @name }"
    )]
    public async Task Name_declared_by_several_other_modules_reports_ORM043(string unit)
    {
        var app = $$"""
            module app;

            entity Ticket { id: String { constraint primary; } }

            {{unit}}
            """;

        var result = Run(app, Sales, Crm);

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM043"]);

        await Assert
            .That(result.Diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains("'Customer', which is declared in more than one module (crm, sales)");

        await Assert.That(Generated(result)).DoesNotContain(" Q(");
    }

    [Test]
    public async Task Name_declared_by_one_other_module_resolves_to_it()
    {
        const string app = """
            module app;

            query q(@name: String) { from o in Order where o.customer.name == @name select o }
            """;

        var result = Run(app, Sales);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(Generated(result)).Contains("FROM \"sales\".\"order\" \"o\"");
        await Assert.That(Generated(result)).Contains("JOIN \"sales\".\"customer\"");
    }

    [Test]
    public async Task Reference_of_a_borrowed_entity_resolves_in_the_module_of_that_entity()
    {
        const string app = """
            module app;

            entity Customer { id: Int { constraint primary; } name: String; }

            query q(@name: String) { from t in Ticket where t.buyer.name == @name select t }
            """;

        const string support = """
            module support;

            entity Customer { id: Int { constraint primary; } name: String; }
            entity Ticket { id: Int { constraint primary; } buyer: Customer; }
            """;

        var result = Run(app, support);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(Generated(result)).Contains("JOIN \"support\".\"customer\"");
    }

    // The terminal entity is borrowed from another module; the bindings still belong to the unit's own.
    [Test]
    [Arguments("Uuid", "Int", "ORM044")]
    [Arguments("Int", "Uuid", null)]
    [Arguments("Int", null, null)]
    public async Task Binding_of_a_mutation_on_a_borrowed_entity_resolves_in_the_module_of_the_unit(
        string ownKey,
        string? borrowedKey,
        string? expected
    )
    {
        var app = $$"""
            module app;

            entity Customer { id: {{ownKey}} { constraint primary; } name: String; }

            mutation q(@id: Int, @key: {{ownKey}}, @name: String) {
              with c = (insert Customer x { x.id = @key x.name = @name })
              insert Ticket t { t.id = @id t.note = c }
            }
            """;

        var support = $$"""
            module support;

            {{(
                borrowedKey is null
                    ? ""
                    : $"entity Customer {{ id: {borrowedKey} {{ constraint primary; }} }}"
            )}}
            entity Ticket { id: Int { constraint primary; } note: Int; }
            """;

        var other = "module other; entity Customer { id: Int { constraint primary; } }";

        var result = borrowedKey is null ? Run(app, support, other) : Run(app, support);

        await Assert.That(result.Results[0].Exception).IsNull();

        await Assert
            .That(result.Diagnostics.Select(x => x.Id))
            .IsEquivalentTo(expected is null ? Array.Empty<string>() : [expected]);
    }

    private static string Generated(GeneratorDriverRunResult result) =>
        string.Concat(result.GeneratedTrees.Select(x => x.ToString()));

    private static GeneratorDriverRunResult Run(params string[] sources) =>
        GeneratorTestHarness
            .CreateDriver([
                .. sources.Select(
                    (x, i) => new TestAdditionalText($"schema/file{i}.goql", x) as AdditionalText
                ),
            ])
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
}
