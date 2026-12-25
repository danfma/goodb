using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Feature 027: the database schema that <c>db("…")</c> names, and what may not be written with it.</summary>
public sealed class SchemaNameEmitTests
{
    private const string Id = "id: Int { constraint primary; }";

    [Test]
    public async Task A_schema_from_db_qualifies_the_table_on_PostgreSQL_and_not_the_namespace()
    {
        var generated = Generate(
            $$"""
            module sales db("public");
            entity Customer db("legacy", "tb_customers") { {{Id}} orders: Set<Order>; }
            entity Order db("tb_orders") { {{Id}} customer: Customer; }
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
            module sales db("Crm");
            entity Customer { {{Id}} }
            """,
            """
            module sales db("Crm");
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
            module sales db("crm");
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
    [Arguments("module sales db(\"other\");")]
    public async Task Files_of_a_module_that_disagree_on_its_schema_are_reported(string header)
    {
        var diagnostics = Diagnostics(
            $$"""
            module sales db("crm");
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
            module sales db("crm");
            query customers() { from c in Customer select c }
            """
        );

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM100"]);
    }

    [Test]
    [Arguments("entity A db(\"x\", \"t\") { ID } entity B db(\"y\", \"T\") { ID }", "SQLite")]
    [Arguments("entity A db(\"x\", \"note\") { ID } entity B db(\"y\", \"note\") { ID }", "SQLite")]
    [Arguments("entity Users { ID } entity B db(\"sales\", \"users\") { ID }", "PostgreSQL")]
    [Arguments("entity A db(\"t\") { ID } entity B db(\"sales\", \"t\") { ID }", "SQLite")]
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
    [Arguments("module sales db(\"a\", \"b\"); entity A { ID }")]
    [Arguments("module sales db(); entity A { ID }")]
    [Arguments("module sales db(\"\"); entity A { ID }")]
    [Arguments("module sales; entity A db(\"a\", \"b\", \"c\") { ID }")]
    [Arguments("module sales; entity A db(\"a\", \"\") { ID }")]
    [Arguments("module sales; entity A db(\"\", \"b\") { ID }")]
    public async Task A_db_that_names_nothing_or_too_much_is_a_syntax_error(string source)
    {
        var diagnostics = Diagnostics(source.Replace("ID", Id, StringComparison.Ordinal));

        await Assert.That(diagnostics.Select(x => x.Id)).Contains("ORM001");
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
