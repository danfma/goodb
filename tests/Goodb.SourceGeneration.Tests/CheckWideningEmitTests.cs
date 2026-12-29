using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// A check states a type only where PostgreSQL would compute in another one than C#: any other change of text would
/// be a new migration for an unchanged schema. CheckWideningConformanceTests runs them on the databases.
/// </summary>
public sealed class CheckWideningEmitTests
{
    [Test]
    [Arguments("b + b > 0", "\"b\" + \"b\" > 0")]
    [Arguments("b - b >= 0 && -b < 1", "\"b\" - \"b\" >= 0 AND - \"b\" < 1")]
    [Arguments("b * b > 0", "CAST(\"b\" AS integer) * \"b\" > 0")]
    [Arguments("(b + b) * b > 0", "CAST(( \"b\" + \"b\" ) AS integer) * \"b\" > 0")]
    [Arguments("b * b * b > 0", "CAST(\"b\" AS integer) * \"b\" * \"b\" > 0")]
    [Arguments("s + s > 0", "CAST(\"s\" AS integer) + \"s\" > 0")]
    [Arguments("s - s > 0", "CAST(\"s\" AS integer) - \"s\" > 0")]
    [Arguments("-s > 0", "- CAST(\"s\" AS integer) > 0")]
    [Arguments("s / s > 0", "CAST(\"s\" AS integer) / \"s\" > 0")]
    [Arguments("s % s > 0", "\"s\" % \"s\" > 0")]
    [Arguments("b / b > 0", "\"b\" / \"b\" > 0")]
    [Arguments("s + 1 > 0 && s * 100000 > 0", "\"s\" + 1 > 0 AND \"s\" * 100000 > 0")]
    [Arguments("n + n > 0 && n * n > 0", "\"n\" + \"n\" > 0 AND \"n\" * \"n\" > 0")]
    [Arguments("~s * ~s > 0", "CAST(( ~ \"s\" ) AS integer) * ( ~ \"s\" ) > 0")]
    [Arguments("(b & 1) + b > 0", "( \"b\" & 1 ) + \"b\" > 0")]
    // A side that is not negative clears the sign of the other, and says how far the result goes.
    [Arguments("(s & b) + b > 0", "( \"s\" & \"b\" ) + \"b\" > 0")]
    [Arguments("(b & s) + b > 0", "( \"b\" & \"s\" ) + \"b\" > 0")]
    [Arguments("(s | b) + b > 0", "CAST(( \"s\" | \"b\" ) AS integer) + \"b\" > 0")]
    [Arguments("big > (1 | 2147483647) - 1", "\"big\" > ( 1 | 2147483647 ) - 1")]
    [Arguments("big < 1000 + 1000", "\"big\" < 1000 + 1000")]
    [Arguments("big < 2000000000 * 2", "\"big\" < CAST(2000000000 AS bigint) * 2")]
    // PostgreSQL reads the sign with the number, so this one is an integer and not the bigint of 2147483648.
    [Arguments("big > -(2147483648) - 1", "\"big\" > CAST(- ( 2147483648 ) AS bigint) - 1")]
    [Arguments("big < n + big", "\"big\" < \"n\" + \"big\"")]
    [Arguments("n + 0.5 > 0", "CAST(\"n\" AS double precision) + 0.5 > 0")]
    [Arguments("d + 0.5 > 0", "\"d\" + 0.5 > 0")]
    [Arguments("f + d > 0", "\"f\" + \"d\" > 0")]
    [Arguments("d == 0.1 + 0.2", "\"d\" = CAST(0.1 AS double precision) + 0.2")]
    // The sign of a number is the same before and after it is converted.
    [Arguments("d == -(0.1)", "\"d\" = - ( 0.1 )")]
    // Whole numbers stay whole, as in C#, whatever they are compared with.
    [Arguments("d == 1 / 2", "\"d\" = 1 / 2")]
    [Arguments("price >= 1 + 2", "\"price\" >= CAST(1 + 2 AS numeric)")]
    [Arguments("f >= 1 + 2", "\"f\" >= CAST(1 + 2 AS real)")]
    public async Task The_definition_states_a_type_only_where_it_is_needed(
        string expression,
        string sql
    )
    {
        var result = Run(expression);

        await Assert.That(result.Diagnostics).IsEmpty();

        await Assert
            .That(string.Concat(result.GeneratedTrees.Select(x => x.ToString())))
            .Contains($"CHECK ({sql})");
    }

    // Without a limit the range of these products is infinite, or no number at all.
    [Test]
    [Timeout(20_000)]
    // 'b + 1' is never zero, so the range has no 0 times infinity, which would end what '|' doubles up to.
    [Arguments("(b + 1)", 140, "| 1", "n")]
    [Arguments("b", 140, "| b", "1")]
    public async Task A_product_of_many_numbers_has_a_range(
        string factor,
        int count,
        string bits,
        string added,
        CancellationToken cancellationToken
    )
    {
        var product = string.Join(" * ", Enumerable.Repeat(factor, count));

        var result = await Task.Run(
                () => Run($"({product} {bits}) + {added} > 0"),
                cancellationToken
            )
            .WaitAsync(cancellationToken);

        await Assert.That(result.Results.Single().Exception).IsNull();
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    [Arguments("price > n")]
    [Arguments("price > (n)")]
    [Arguments("(price) > ((n))")]
    [Arguments("price > n + 1")]
    [Arguments("f > (n)")]
    public async Task SQLite_never_converts_to_a_number_type_that_loses_digits(string expression)
    {
        var sqlite = Run(expression)
            .GeneratedTrees.SelectMany(x => x.ToString().Split('\n'))
            .First(x => x.Contains("CREATE TABLE IF NOT EXISTS \"app.sample\""));

        await Assert.That(sqlite).Contains("CHECK (");
        await Assert.That(sqlite).DoesNotContain("AS numeric)");
        await Assert.That(sqlite).DoesNotContain("AS real)");
    }

    private static Microsoft.CodeAnalysis.GeneratorDriverRunResult Run(string expression)
    {
        var source = $$"""
            module app;

            abstract entity Base {
              id: Int @primary;
              b: Byte; s: Short; n: Int; big: Long; f: Float; d: Double; price: Decimal;
            }

            entity Sample extending Base {
              rules {
                check({{expression}});
              }
            }
            """;

        return GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", source))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
    }
}
