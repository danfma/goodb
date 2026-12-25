using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Feature 027: the database schema that <c>@table</c> or <c>@schema</c> names, and what may not be written with it.</summary>
public sealed class SchemaNameEmitTests
{
    private const string Id = "@primary id: Int;";

    [Test]
    public async Task A_schema_from_db_qualifies_the_table_on_PostgreSQL_and_not_the_namespace()
    {
        var generated = Generate(
            $$"""
            @schema("public")
            module sales;
            @table("tb_customers", schema: "legacy")
            entity Customer { {{Id}} orders: Set<Order>; }
            @table("tb_orders")
            entity Order { {{Id}} customer: Customer; }
            entity Note { {{Id}} }

            query orders() { from o in Order select { id = o.customer.id } }
            """
        );

        await Assert.That(generated).Contains("FROM \"public\".\"tb_orders\"");
        await Assert.That(generated).Contains("\"legacy\".\"tb_customers\"");
        await Assert.That(generated).Contains("CREATE TABLE IF NOT EXISTS \"public\".\"note\"");
        await Assert.That(generated).Contains("CREATE TABLE IF NOT EXISTS \"tb_customers\"");
        await Assert.That(generated).Contains("CREATE TABLE IF NOT EXISTS \"public.note\"");
        await Assert.That(generated).Contains("CREATE SCHEMA IF NOT EXISTS \"legacy\"");
        await Assert.That(generated).DoesNotContain("CREATE SCHEMA IF NOT EXISTS \"public\"");
        await Assert.That(generated).Contains("namespace Sales;");
    }

    [Test]
    public async Task Units_of_another_file_follow_the_schema_of_the_entity()
    {
        var generated = Generate(
            $$"""
            @schema("Crm")
            module sales;
            entity Customer { {{Id}} }
            """,
            """
            @schema("Crm")
            module sales;
            query customers() { from c in Customer select c }
            """
        );

        await Assert.That(generated).Contains("FROM \"Crm\".\"customer\"");
    }

    [Test]
    public async Task A_file_of_units_need_not_repeat_the_schema()
    {
        var diagnostics = Diagnostics(
            $$"""
            @schema("crm")
            module sales;
            entity Customer { {{Id}} }
            """,
            """
            module sales;
            query customers() { from c in Customer select c }
            """
        );

        await Assert.That(diagnostics).IsEmpty();
    }

    [Test]
    [Arguments("module sales;")]
    [Arguments("@schema(\"other\") module sales;")]
    public async Task Files_of_a_module_that_disagree_on_its_schema_are_reported(string header)
    {
        var diagnostics = Diagnostics(
            $$"""
            @schema("crm")
            module sales;
            entity Customer { {{Id}} }
            """,
            $$"""
            {{header}}
            entity Order { {{Id}} }
            """
        );

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM100"]);
    }

    [Test]
    public async Task A_file_of_units_that_names_another_schema_is_reported()
    {
        var diagnostics = Diagnostics(
            $$"""
            module sales;
            entity Customer { {{Id}} }
            """,
            """
            @schema("crm")
            module sales;
            query customers() { from c in Customer select c }
            """
        );

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM100"]);
    }

    [Test]
    [Arguments(
        "@table(\"t\", schema: \"x\") entity A { ID } @table(\"T\", schema: \"y\") entity B { ID }",
        "SQLite"
    )]
    [Arguments(
        "@table(\"note\", schema: \"x\") entity A { ID } @table(\"note\", schema: \"y\") entity B { ID }",
        "SQLite"
    )]
    [Arguments(
        "entity Users { ID } @table(\"users\", schema: \"sales\") entity B { ID }",
        "PostgreSQL"
    )]
    [Arguments(
        "@table(\"t\") entity A { ID } @table(\"t\", schema: \"sales\") entity B { ID }",
        "SQLite"
    )]
    public async Task Entities_that_are_one_table_on_a_database_are_reported_once(
        string entities,
        string database
    )
    {
        var diagnostics = Diagnostics(
            "module sales; " + entities.Replace("ID", Id, StringComparison.Ordinal)
        );

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM013"]);

        await Assert
            .That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains($"on {database}");
    }

    [Test]
    [Arguments("@schema(\"a\", \"b\") module sales; entity A { ID }")]
    [Arguments("@schema() module sales; entity A { ID }")]
    [Arguments("@schema(\"\") module sales; entity A { ID }")]
    [Arguments("module sales; @table(\"a\", \"b\") entity A { ID }")]
    [Arguments("module sales; @table(\"a\", schema: \"\") entity A { ID }")]
    [Arguments("module sales; @table(\"\", schema: \"b\") entity A { ID }")]
    public async Task A_database_name_that_is_empty_or_one_too_many_is_refused(string source)
    {
        var diagnostics = Diagnostics(source.Replace("ID", Id, StringComparison.Ordinal));

        await Assert.That(diagnostics.Select(x => x.Id)).Contains("ORM109");
    }

    [Test]
    public async Task A_schema_of_several_lines_is_refused_once()
    {
        var diagnostics = Diagnostics(
            $"@schema(\"a\nb\") module sales; entity A {{ {Id} }} entity B {{ {Id} }}"
        );

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM036"]);
    }

    private static string Generate(params string[] sources)
    {
        var text = new StringBuilder();

        foreach (
            var file in Run(sources)
                .Results[0]
                .GeneratedSources.OrderBy(x => x.HintName, StringComparer.Ordinal)
        )
        {
            text.Append(file.SourceText);
        }

        return text.ToString().Replace("\\\"", "\"");
    }

    private static List<Diagnostic> Diagnostics(params string[] sources) =>
        [.. Run(sources).Diagnostics];

    private static GeneratorDriverRunResult Run(string[] sources) =>
        GeneratorTestHarness
            .CreateDriver([.. sources.Select((x, i) => new TestAdditionalText($"file{i}.goql", x))])
            .RunGenerators(CSharpCompilation.Create("schemas"))
            .GetRunResult();
}
