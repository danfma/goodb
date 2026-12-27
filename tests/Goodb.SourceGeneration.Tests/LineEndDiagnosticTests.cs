using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Goodb.SourceGeneration.Tests;

/// <summary>ORM530: a text over several lines keeps the line ends of its file, which Git may change.</summary>
public sealed class LineEndDiagnosticTests
{
    private const string Entity = """
        module app;

        entity Item {
          id: Int @primary;
          note: String @default("one
        two") @check("length(note) > 0
        and 1 = 1", language: "sql", name: "item_note");
        }
        """;

    private const string Unit = """
        query q() { from i in Item where i.note == "a
        b" select i }
        """;

    [Test]
    public async Task Each_text_with_a_carriage_return_is_warned_of_once()
    {
        var result = Run("schema/app.goql", WithCrlf(Entity + "\n" + Unit));
        var warnings = result.Diagnostics.Where(x => x.Id == "ORM530").ToList();

        await Assert.That(warnings.Count).IsEqualTo(3);
        await Assert.That(warnings.All(x => x.Severity == DiagnosticSeverity.Warning)).IsTrue();
        await Assert
            .That(warnings[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains("*.goql text eol=lf");

        await Assert
            .That(warnings.Select(x => x.Location.GetLineSpan().StartLinePosition.Line))
            .IsEquivalentTo([4, 5, 8]);

        // A warning leaves the schema and the units as they were: what they declare is generated.
        await Assert.That(result.Diagnostics.Length).IsEqualTo(3);
        await Assert.That(result.GeneratedTrees.Any(x => x.ToString().Contains(" Q("))).IsTrue();
    }

    [Test]
    public async Task Line_ends_outside_a_text_and_an_escape_are_no_warning()
    {
        var text =
            WithCrlf("module app;\n\nentity Item {\n  id: Int @primary;\n  note: String;\n}\n")
            + "query q() { from i in Item where i.note == \"a\\r\\nb\" select i }\r\n";

        await Assert.That(Run("schema/app.goql", text).Diagnostics).IsEmpty();
    }

    // Git changes a CRLF, and no carriage return that is alone: 'eol=lf' would not take the warning away.
    [Test]
    public async Task A_carriage_return_alone_is_no_warning()
    {
        const string text =
            "module app;\nentity Item { id: Int @primary; note: String @default(\"a\rb\"); }\n";

        await Assert.That(Run("schema/app.goql", text).Diagnostics).IsEmpty();
    }

    [Test]
    public async Task A_text_of_a_migration_is_warned_of_and_a_sql_block_is_not()
    {
        var migration = WithCrlf(
            """
            module app;

            create module app;
            create entity Item { id: Int @primary; note: String @default("one
            two"); }
            postgres::sql {
              SELECT 1;
            }
            """
        );

        var result = GeneratorTestHarness
            .CreateDriver(
                new TestAdditionalText(
                    "/work/App/schema/app.goql",
                    "module app;\nentity Item { id: Int @primary; note: String @default(\"x\"); }\n"
                ),
                new TestAdditionalText("/work/App/migrations/0001_create.goml", migration),
                new TestAdditionalText(
                    "/work/App/migrations/migrations.lock",
                    "goodb-migrations 1 naming=snake_case\ncreate "
                        + Goodb.SourceGeneration.Migrations.Files.MigrationHash.Of(migration).Value
                        + " 1\n"
                )
            )
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();

        var warning = result.Diagnostics.Single(x => x.Id == "ORM530");

        await Assert.That(warning.Location.GetLineSpan().Path).EndsWith("0001_create.goml");
        await Assert
            .That(warning.GetMessage(CultureInfo.InvariantCulture))
            .Contains("*.goml text eol=lf");
    }

    private static string WithCrlf(string text) => text.Replace("\r\n", "\n").Replace("\n", "\r\n");

    private static GeneratorDriverRunResult Run(string path, string text) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText(path, text))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
}
