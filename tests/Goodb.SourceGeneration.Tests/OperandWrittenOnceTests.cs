using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// An operand that the SQL writes twice doubles with every level it is nested in, so the text of a unit must grow
/// with what is written and no faster.
/// </summary>
public sealed class OperandWrittenOnceTests
{
    private const int Levels = 12;

    // Far above what twelve levels take when each operand is written once, and far below two to the twelfth.
    private const int Bound = 40_000;

    [Test]
    public async Task A_suffix_nested_in_the_argument_of_a_suffix_is_written_once()
    {
        var expression = Nested("a.writer.name", x => $"a.title.EndsWith({x} ? a.title : \"z\")");

        await Assert.That(await GeneratedLength(expression)).IsLessThan(Bound);
    }

    [Test]
    public async Task A_suffix_nested_in_the_text_of_a_suffix_is_written_once()
    {
        var expression = Nested("a.writer.name", x => $"({x} ? a.title : \"z\").EndsWith(\"z\")");

        await Assert.That(await GeneratedLength(expression)).IsLessThan(Bound);
    }

    // SQLite narrows the rows of a whole number compared with a Decimal before it compares them as text.
    [Test]
    public async Task A_decimal_compared_with_a_whole_column_is_written_once()
    {
        var expression = "a.words == a.price";

        for (var i = 1; i < Levels; i++)
        {
            expression = $"a.words == ({expression} ? a.price : 0)";
        }

        await Assert.That(await GeneratedLength(expression)).IsLessThan(Bound);
    }

    // A side without a condition cannot nest another comparison, so the rows are still narrowed by the index.
    [Test]
    public async Task A_decimal_made_of_a_length_still_narrows_the_whole_column()
    {
        var generated = UnitRun.Generated(
            "query q() { from a in Article where a.words == a.title.Length * a.price select a }"
        );

        await Assert.That(generated).Contains("AS INTEGER)");
    }

    private static string Nested(string innermost, Func<string, string> level)
    {
        var expression = $"a.title.EndsWith({innermost})";

        for (var i = 1; i < Levels; i++)
        {
            expression = level(expression);
        }

        return expression;
    }

    private static async Task<int> GeneratedLength(string condition)
    {
        var result = UnitRun.Of($"query q() {{ from a in Article where {condition} select a }}");

        await Assert.That(result.Diagnostics).IsEmpty();

        return result
            .GeneratedTrees.Single(x => x.FilePath.Contains("Queries", StringComparison.Ordinal))
            .Length;
    }
}
