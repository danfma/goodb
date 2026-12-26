using System.Globalization;
using Microsoft.CodeAnalysis.CSharp;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Where the <c>;</c> of a module is missing, it is looked for at the first <c>@name</c> of a later line.</summary>
public sealed class ModuleSemicolonTests
{
    [Test]
    [Arguments("module app\n@schema(\"x\")\n", "schema")]
    [Arguments("module app @x(\n@y)\n", "y")]
    public async Task It_is_looked_for_at_a_name_of_a_later_line(string text, string found)
    {
        var diagnostics = GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", text))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult()
            .Diagnostics.Select(x => x.GetMessage(CultureInfo.InvariantCulture));

        await Assert
            .That(diagnostics)
            .Contains(
                $"GoodbQL syntax error: expected ';' after the module declaration but found '{found}'"
            );
    }
}
