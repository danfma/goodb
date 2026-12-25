using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>The SQL of a computed value written to a <c>Byte</c>.</summary>
public sealed class ByteRangeEmitTests
{
    private const string Schema = """
        module shop;

        entity Item { id: Int { constraint primary; } tiny: Byte; small: Short; letter: Char; }
        """;

    [Test]
    public async Task Only_PostgreSql_holds_a_computed_Byte_within_its_range()
    {
        var generated = Generated(
            "mutation m(@id: Int, @by: Byte) { update Item i where i.id == @id set { i.tiny += @by } }"
        );

        await Assert
            .That(generated)
            .Contains(
                """
                "tiny" = CAST((CAST("tiny" AS integer) + CAST($1 AS integer) - 128) * 256 AS smallint) / 256 + 128
                """
            );

        await Assert
            .That(generated)
            .Contains(
                """
                "tiny" = "tiny" + @p1 WHERE
                """
            );
    }

    [Test]
    [Arguments("i.small += @by")]
    [Arguments("i.tiny = @by")]
    [Arguments("i.tiny = i.tiny")]
    public async Task Other_values_are_written_as_they_are(string assignment)
    {
        var generated = Generated(
            $"mutation m(@id: Int, @by: Byte) {{ update Item i where i.id == @id set {{ {assignment} }} }}"
        );

        await Assert.That(generated).DoesNotContain("* 256");
    }

    // The only computed values that could leave the range of a Byte or a Char are those of '+=' and '-='.
    [Test]
    [Arguments("i.tiny = i.tiny + 1", "ORM065")]
    [Arguments("i.tiny = -i.tiny", "ORM065")]
    [Arguments("i.letter += i.letter", "ORM065")]
    [Arguments("i.letter = i.letter + \"a\"", "ORM065")]
    public async Task A_wider_computed_value_is_refused_by_the_build(string assignment, string id)
    {
        var diagnostics = Driver(
            $"mutation m(@id: Int) {{ update Item i where i.id == @id set {{ {assignment} }} }}"
        ).Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo([id]);
    }

    private static string Generated(string unit) =>
        string.Join("\n", Driver(unit).GeneratedTrees.Select(x => x.ToString()));

    private static Microsoft.CodeAnalysis.GeneratorDriverRunResult Driver(string unit) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/shop.goql", $"{Schema}\n{unit}"))
            .RunGenerators(Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("Test"))
            .GetRunResult();
}
