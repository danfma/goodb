using System.Globalization;
using Microsoft.CodeAnalysis.CSharp;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// A new line ends a module declaration (090); an annotation on a later line belongs to what follows (Rule 7), and
/// two items on one line without <c>;</c> report <c>ORM655</c>.
/// </summary>
public sealed class ModuleSemicolonTests
{
    [Test]
    public async Task An_annotation_on_a_later_line_belongs_to_what_follows_not_to_the_module()
    {
        var diagnostics = GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", "module app\n@schema(\"x\")\n"))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult()
            .Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM108"]);
    }

    [Test]
    public async Task A_declaration_on_the_same_line_without_semicolon_reports_ORM655()
    {
        var diagnostics = GeneratorTestHarness
            .CreateDriver(
                new TestAdditionalText(
                    "schema/app.goql",
                    "module app; entity E { id: Int @primary }"
                )
            )
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult()
            .Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM655"]);

        await Assert
            .That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains("put ';' between 'app' and 'entity'");
    }
}
