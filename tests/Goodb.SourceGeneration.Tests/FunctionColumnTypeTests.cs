using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Feature 062: <c>@postgres::column_type</c> on the parameters and the result of a function of the database.</summary>
public class FunctionColumnTypeTests
{
    private const string Range = "@postgres::column_type(\"daterange\")";

    private const string Schema = $$"""
        module d;
        session window: String;
        function typed(period: String {{Range}}): Bool = postgres::"pg_catalog.upper_inf", sqlite::"open_ended";
        function plain(period: String): Bool = "pg_catalog.upper_inf";
        function hull(one: String {{Range}}, other: String {{Range}}): String {{Range}} = "pg_catalog.range_merge";
        function short_text(value: Uuid @postgres::column_type("varchar(36)")): Int = "pg_catalog.length";
        entity E { id: Int @primary; period: String {{Range}}; note: String; }
        """;

    [Test]
    [Arguments("typed(e.period)", "\"pg_catalog\".\"upper_inf\"(\"period\")")]
    [Arguments("typed(e.note)", "\"pg_catalog\".\"upper_inf\"(\"note\"::daterange)")]
    [Arguments("typed(x)", "\"pg_catalog\".\"upper_inf\"($1::daterange)")]
    [Arguments("typed(session::window)", "\"pg_catalog\".\"upper_inf\"($1::daterange)")]
    [Arguments("typed(\"empty\")", "\"pg_catalog\".\"upper_inf\"($1::daterange)")]
    [Arguments(
        "typed(hull(e.period, x))",
        "\"pg_catalog\".\"upper_inf\"(\"pg_catalog\".\"range_merge\"(\"period\", $1::daterange))"
    )]
    [Arguments("plain(e.period)", "\"pg_catalog\".\"upper_inf\"(CAST(\"period\" AS text))")]
    [Arguments("plain(x)", "\"pg_catalog\".\"upper_inf\"($1)")]
    public async Task An_argument_is_cast_unless_it_is_a_column_of_the_type(
        string condition,
        string sql
    )
    {
        var generated = Generated(
            $"query q(x: String) {{ from e in E where {condition} || e.id == 1 select e }}"
        );

        await Assert.That(generated).Contains(sql);
    }

    [Test]
    public async Task A_Uuid_is_cast_to_the_type_with_its_length()
    {
        var generated = Generated("query q(x: Uuid) { select { n = short_text(x) } }");

        await Assert.That(generated).Contains("\"pg_catalog\".\"length\"($1::varchar(36))");
    }

    [Test]
    public async Task A_result_with_a_column_type_is_read_as_text()
    {
        var generated = Generated(
            "query q(x: String) { from e in E select { h = hull(e.period, x) } }"
        );

        await Assert
            .That(generated)
            .Contains(
                "CAST(\"pg_catalog\".\"range_merge\"(\"e\".\"period\", $1::daterange) AS text)"
            );
    }

    [Test]
    public async Task SQLite_reads_the_same_text_with_the_annotation_or_without_it()
    {
        var generated = Generated(
            "query q(x: String) { from e in E where typed(x) || e.id == 1 select e }"
        );

        await Assert.That(generated).Contains("\"open_ended\"(@p1)");
        await Assert.That(generated).DoesNotContain("@p1::");
    }

    [Test]
    [Arguments("String @column_type(\"daterange\")", "ORM390")]
    [Arguments("String @sqlite::column_type(\"daterange\")", "ORM391")]
    [Arguments("String @postgres::column_type(\"date range\")", "ORM392")]
    [Arguments("Int @postgres::column_type(\"int4range\")", "ORM393")]
    [Arguments("List<String> @postgres::column_type(\"daterange\")", "ORM393")]
    [Arguments("String @unique", "ORM036")]
    [Arguments("String @postgres::policy(true)", "ORM036")]
    [Arguments("String @column(\"x\")", "ORM036")]
    public async Task A_parameter_takes_a_column_type_as_a_member_does(string type, string id)
    {
        var diagnostics = Diagnostics($"module d; function f(a: {type}): Bool = \"f\";");

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo([id]);
    }

    [Test]
    public async Task The_result_is_judged_too_and_named()
    {
        var diagnostics = Diagnostics(
            "module d; function f(): Int? @postgres::column_type(\"int4range\") = \"f\";"
        );

        await Assert.That(diagnostics.Single().Id).IsEqualTo("ORM393");

        await Assert
            .That(diagnostics.Single().GetMessage(CultureInfo.InvariantCulture))
            .StartsWith("The result of function 'f' cannot be kept");
    }

    // While a function is being typed, the key of the entity below stays its own.
    [Test]
    [Arguments("function f(a: Int): Bool")]
    [Arguments("function f(a: Int")]
    [Arguments("function f(a: String @postgres::column_type(\"daterange\")")]
    public async Task An_unfinished_function_leaves_the_annotations_of_the_next_declaration(
        string unfinished
    )
    {
        var diagnostics = Diagnostics(
            $$"""
            module d;
            {{unfinished}}
            @primary(tenant, id)
            entity Operation { tenant: Int; id: Int; }
            """
        );

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM001"]);
    }

    [Test]
    public async Task A_column_type_may_stand_on_a_line_of_its_own()
    {
        var diagnostics = Diagnostics(
            """
            module d;
            function f(
              a: String
                @postgres::column_type("daterange"),
              b: String
                @postgres::column_type("daterange")
            ): String
              @postgres::column_type("daterange")
              = "f";
            entity E { id: Int @primary; }
            """
        );

        await Assert.That(diagnostics).IsEmpty();
    }

    private static string Generated(string unit)
    {
        var result = Run($"{Schema}\n{unit}");

        if (!result.Diagnostics.IsEmpty)
        {
            throw new InvalidOperationException(string.Join('\n', result.Diagnostics));
        }

        return string.Join('\n', result.GeneratedTrees.Select(x => x.ToString()));
    }

    private static IReadOnlyList<Diagnostic> Diagnostics(string file) => [.. Run(file).Diagnostics];

    private static GeneratorDriverRunResult Run(string file) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", file))
            .RunGenerators(CSharpCompilation.Create("Test"), CancellationToken.None)
            .GetRunResult();
}
