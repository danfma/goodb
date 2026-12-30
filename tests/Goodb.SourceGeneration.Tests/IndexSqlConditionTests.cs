using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>The condition of an index written in SQL (063), by the rules of a check in SQL (061).</summary>
public sealed class IndexSqlConditionTests
{
    private const string Sql = "language: \"sql\", name: \"n\"";

    [Test]
    [Arguments("index(b, where: \"b > 0\", language: \"sql\");", "ORM502", "an index")]
    [Arguments("unique(b, where: \"b > 0\", language: \"sql\");", "ORM502", "an index")]
    [Arguments("index(b, where: b > 0, language: \"sql\", name: \"n\");", "ORM501", "index(")]
    [Arguments("index(b, where: \"b > 0\", language: \"tsql\", name: \"n\");", "ORM500", "tsql")]
    [Arguments("index(b, where: \"b > 0)\", language: \"sql\", name: \"n\");", "ORM503", "index")]
    [Arguments(
        "unique(b, where: \"b > 0; DROP TABLE e\", language: \"sql\", name: \"n\");",
        "ORM503",
        "';'"
    )]
    [Arguments("index(b, where: \"s <> $$)$$\", language: \"sql\", name: \"n\");", "ORM503", "')'")]
    [Arguments("index(b, language: \"sql\");", "ORM109", "'where:'")]
    [Arguments("unique(b, language: \"sql\");", "ORM109", "language")]
    [Arguments("index(b, where: \"missing > 0\");", "ORM031", "missing")]
    [Arguments("index(b, where: \"std::now() == std::now()\");", "ORM509", "function")]
    [Arguments("index(b, where: \"length(s) > 0\");", "ORM374", "language: \"sql\"")]
    public async Task What_an_index_cannot_take_is_refused(
        string annotations,
        string id,
        string message
    )
    {
        var diagnostics = Diagnostics(annotations, "");

        await Assert
            .That(string.Join("\n", diagnostics.Select(x => x.ToString())))
            .Contains(message);

        await Assert.That(diagnostics.Select(x => x.Id).Distinct()).IsEquivalentTo([id]);
    }

    [Test]
    public async Task Sql_index_without_quotes_shows_the_rules_form()
    {
        var diagnostic = Diagnostics("index(b, where: b > 0, language: \"sql\", name: \"n\");", "")
            .Single();

        await Assert.That(diagnostic.Id).IsEqualTo("ORM501");

        await Assert
            .That(diagnostic.GetMessage(CultureInfo.InvariantCulture))
            .Contains(
                "as in index(code, where: \"deleted_at IS NULL\", language: \"sql\", name: \"ix_code\")"
            )
            .And.DoesNotContain("@index");
    }

    [Test]
    [Arguments("postgres::index(b, where: \"s <> $$)$$\", language: \"sql\", name: \"n\");")]
    [Arguments("index(b, language: \"sql\", name: \"n\", where: \"length(s) > 0\");")]
    public async Task SQL_that_stays_in_its_parentheses_is_accepted(string annotations)
    {
        var diagnostics = Diagnostics(annotations, "");

        await Assert.That(diagnostics.Select(x => x.ToString())).IsEmpty();
    }

    [Test]
    public async Task A_text_without_a_language_is_the_condition_that_it_writes()
    {
        var quoted = IndexStatements("index(b, where: \"b > 0\");");
        var plain = IndexStatements("index(b, where: b > 0);");

        await Assert.That(quoted).Contains("CREATE INDEX IF NOT EXISTS");
        await Assert.That(quoted).IsEqualTo(plain);
    }

    [Test]
    public async Task The_statement_of_a_conflict_repeats_the_SQL_of_the_index()
    {
        var generated = Generated($"unique(b, where: \"s = 'x' OR s = 'y'\", {Sql});", Unit("e.b"));

        await Assert.That(generated).Contains("ON CONFLICT (\"b\") WHERE (s = 'x' OR s = 'y')");
    }

    [Test]
    [Arguments("e.b", "ORM512", "SQL")]
    [Arguments("e.b where e.s == \"x\"", "ORM511", "SQL")]
    public async Task Where_cannot_pick_a_condition_in_SQL(string target, string id, string message)
    {
        var diagnostics = Diagnostics(
            $"unique(b, where: \"s = 'x'\", {Sql}); "
                + "unique(b, where: \"s = 'y'\", language: \"sql\", name: \"m\");",
            Unit(target)
        );

        await Assert.That(diagnostics.Select(x => x.Id).Distinct()).IsEquivalentTo([id]);

        await Assert
            .That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains(message);
    }

    [Test]
    public async Task Where_picks_the_condition_of_GoodbQL_beside_one_in_SQL()
    {
        var diagnostics = Diagnostics(
            $"unique(b, where: \"s = 'x'\", {Sql}); unique(b, where: s == \"y\", name: \"m\");",
            Unit("e.b where e.s == \"y\"")
        );

        await Assert.That(diagnostics.Select(x => x.ToString())).IsEmpty();
    }

    // SQLite reads an integer key as the number of the row, which no index of it holds under that name.
    [Test]
    [Arguments("e.id, e.b", "unique(id, b, where: b > 0);")]
    [Arguments("e.id, e.b", "unique(id, b, where: \"b > 0\", language: \"sql\", name: \"n\");")]
    public async Task A_partial_index_over_the_key_of_the_row_is_no_conflict_target(
        string target,
        string annotations
    )
    {
        var diagnostics = Diagnostics(annotations, Unit(target));

        await Assert.That(diagnostics.Select(x => x.Id).Distinct()).IsEquivalentTo(["ORM093"]);

        await Assert
            .That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains("SQLite");
    }

    [Test]
    [Arguments("check(at < std::now(), name: \"c\");", "")]
    [Arguments("check(\"at < std::now()\", name: \"c\");", "")]
    [Arguments("", "@check(at < std::now())")]
    public async Task A_check_that_calls_a_function_is_told_so(string annotations, string member)
    {
        var diagnostics = Diagnostics(annotations, "", member);

        await Assert.That(diagnostics.Select(x => x.Id).Distinct()).IsEquivalentTo(["ORM132"]);

        await Assert
            .That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains("function");
    }

    [Test]
    public async Task A_check_of_a_scalar_that_calls_a_function_is_told_so()
    {
        var diagnostics = Diagnostics(
            "",
            "",
            declarations: "scalar Past extending DateTime @check(value < std::now())",
            type: "Past"
        );

        await Assert.That(diagnostics.Select(x => x.Id).Distinct()).IsEquivalentTo(["ORM132"]);
    }

    // The generated source also holds the text of the schema, so only the statements are compared.
    private static string IndexStatements(string annotations) =>
        string.Join(
            "\n",
            Generated(annotations, "").Split('\n').Where(x => x.Contains("CREATE INDEX"))
        );

    private static string Unit(string target) =>
        "mutation put(id: Int, b: Int, s: String) "
        + $"{{ insert E e matched by {target} {{ e.id = id; e.b = b; e.s = s }} else discard }}";

    private static string Generated(string annotations, string units) =>
        string.Join(
            "\n",
            Run(annotations, units, "", "", "DateTime?").GeneratedTrees.Select(x => x.ToString())
        );

    private static ImmutableArray<Diagnostic> Diagnostics(
        string annotations,
        string units,
        string member = "",
        string declarations = "",
        string type = "DateTime?"
    ) => Run(annotations, units, member, declarations, type).Diagnostics;

    private static GeneratorDriverRunResult Run(
        string rules,
        string units,
        string member,
        string declarations,
        string type
    ) =>
        GeneratorTestHarness
            .CreateDriver(
                new TestAdditionalText(
                    "schema/app.goql",
                    $$"""
                    module app
                    {{declarations}}
                    abstract entity Base {
                      b: Int;
                      s: String;
                      at: {{type}} {{member}};
                    }
                    entity E extending Base {
                      id: Int @primary;
                      {{(string.IsNullOrWhiteSpace(rules) ? "" : $"rules {{ {rules} }}")}}
                    }
                    {{units}}
                    """
                )
            )
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
}
