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
    [Arguments("big < 1000 + 1000", "\"big\" < 1000 + 1000")]
    [Arguments("big < 2000000000 * 2", "\"big\" < CAST(2000000000 AS bigint) * 2")]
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

    private static Microsoft.CodeAnalysis.GeneratorDriverRunResult Run(string expression)
    {
        var source = $$"""
            module app;

            @check({{expression}})
            entity Sample {
              @primary id: Int;
              b: Byte; s: Short; n: Int; big: Long; f: Float; d: Double; price: Decimal;
            }
            """;

        return GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", source))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
    }
}
