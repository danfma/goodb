using System.Globalization;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A check is a condition that both databases can run, or the build refuses it (ORM132).</summary>
public sealed class CheckConditionTests
{
    private const string Members = """
        id: Int @primary;
          n: Int; m: Int; d: Double; price: Decimal; s: String; t: String; b: Bool; day: Date;
        """;

    [Test]
    [Arguments("n")]
    [Arguments("!n")]
    [Arguments("n && m")]
    [Arguments("s + t == s")]
    [Arguments("s - t > 0")]
    [Arguments("s + n > 1")]
    [Arguments("n + m > s")]
    [Arguments("d % 2 == 0")]
    [Arguments("price % 2 == 0")]
    [Arguments("n % 1.5 == 0")]
    [Arguments("n > 1.5")]
    [Arguments("price + 1 > 0")]
    [Arguments("-price < 0")]
    [Arguments("d * 2 > price + n")]
    [Arguments("(price + 1) & 1 == 0")]
    [Arguments("-price & 1 == 0")]
    [Arguments("(n * 1.5) % 2 == 0")]
    [Arguments("n % 1e-3 == 0")]
    [Arguments("n % 1e3 == 0")]
    [Arguments("n & 1E3 == 0")]
    [Arguments("n | 2e+1 == 0")]
    [Arguments("~1e3 == 0")]
    [Arguments("~(n + d) == 0")]
    [Arguments("day + 1 > day")]
    [Arguments("day - day > 0")]
    [Arguments("b + 1 > 0")]
    [Arguments("1 == \"a\"")]
    [Arguments("n * 2 > \"5\"")]
    [Arguments("s == t + 1")]
    [Arguments("(n > 1) == n")]
    [Arguments("n / +0 == 1")]
    [Arguments("n / -(0) == 1")]
    [Arguments("n % -0 == 1")]
    [Arguments("price >= 1.5 + 2")]
    [Arguments("price >= 2000000000 * 2")]
    [Arguments("price < 10000000000000000 * 10000000000000")]
    [Arguments("price > -9223372036854775807 * 9223372036854775807")]
    public async Task What_a_database_would_refuse_or_misread_is_refused(string check)
    {
        await Assert.That(Ids(check)).Contains("ORM132");
    }

    [Test]
    [Arguments("n > 1 && (m < 2 || !b)")]
    [Arguments("b")]
    [Arguments("!(!b)")]
    [Arguments("(!b) == b")]
    [Arguments("b == (n > 1)")]
    [Arguments("(n > 1) == (m > 1)")]
    [Arguments("n + m * 2 - 1 > n / 2 % 3")]
    [Arguments("-n < 1 && - -n > -1 && +n > 0")]
    [Arguments("n & 1 == 0 || n | 1 > ~m")]
    [Arguments("(n + m) & 1 == 0 && -(n - 1) % 2 == 0")]
    [Arguments("d * 2 > n + m")]
    [Arguments("s != \"\" && \"a\" == \"a\" && 1 > 0")]
    [Arguments("(day) > \"2024-01-01\" && price < 5")]
    [Arguments("((n)) == 1")]
    [Arguments("price > +0")]
    [Arguments("+price > 0")]
    [Arguments("+1.5 > price")]
    [Arguments("price < +1.5")]
    [Arguments("price >= 1 + 2")]
    [Arguments("price >= -(1 + 2)")]
    [Arguments("price >= +(1 + 2)")]
    [Arguments("price >= ~(1 + 2)")]
    [Arguments("price >= (1 + 2) * 3")]
    [Arguments("1 + 2 <= price")]
    [Arguments("price >= -(1)")]
    [Arguments("price >= 3000000000 + 1")]
    [Arguments("d < 2000000000 * 2")]
    [Arguments("price > -9223372036854775807 * 1")]
    [Arguments("price > 9223372036854775807 * 0")]
    public async Task A_condition_both_databases_run_is_accepted(string check)
    {
        await Assert.That(Ids(check)).IsEmpty();
    }

    // What does not parse is reported as any syntax of the language that does not (ORM001, or ORM020 for '=').
    [Test]
    [Arguments("n == n == n")]
    [Arguments("n >")]
    [Arguments("n n")]
    [Arguments("> n")]
    [Arguments("n > 1 > 0")]
    [Arguments("n > 1;")]
    [Arguments("n > 1 && ")]
    [Arguments("&& b")]
    [Arguments("b !")]
    [Arguments("n > 1.5.5")]
    [Arguments("n ^ 2 == 0")]
    [Arguments("n << 1 > 0")]
    [Arguments("n ? 1 : 0")]
    [Arguments("n > $1")]
    [Arguments("n, m")]
    [Arguments("()")]
    public async Task What_does_not_parse_is_a_syntax_error(string check)
    {
        await Assert.That(Ids(check)).Contains("ORM001");
    }

    private static IEnumerable<string> Ids(string check) =>
        GeneratorTestHarness
            .CreateDriver(
                new TestAdditionalText(
                    "schema/app.goql",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"module app;\n@check({check}) entity A {{ {Members} }}"
                    )
                )
            )
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult()
            .Diagnostics.Select(x => x.Id);
}
