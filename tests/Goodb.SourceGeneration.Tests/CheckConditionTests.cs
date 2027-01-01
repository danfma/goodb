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
          o: Int?; od: Double?; t2: String?; ob: Bool?; od2: Date?; op: Decimal?; of: Float?;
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
    [Arguments("1 + day > day")]
    [Arguments("day + day > day")]
    [Arguments("day * 2 > day")]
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
    [Arguments("day + 1 > day && n > 1")]
    [Arguments("(day - day) * 2 > n")]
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

    // '??' is COALESCE in both databases (078), and takes what '??' takes anywhere else (025, FR-014).
    [Test]
    [Arguments("(o ?? 0) <= 5")]
    [Arguments("(o ?? o ?? 0) <= 5")]
    [Arguments("(o ?? n) > m")]
    [Arguments("(o ?? 0) * 2 - -(o ?? 1) > 0")]
    [Arguments("(o ?? 0) + 1 > 0")]
    [Arguments("(od ?? n) > 0.5")]
    [Arguments("(t2 ?? s) == s")]
    [Arguments("(s ?? \"\") != \"\"")]
    [Arguments("ob ?? true")]
    [Arguments("b && (ob ?? false)")]
    [Arguments("(od2 ?? \"2024-01-01\") > \"2000-01-01\"")]
    public async Task A_fallback_both_databases_compute_is_accepted(string check)
    {
        await Assert.That(Ids(check)).IsEmpty();
    }

    // A required member that is no String has nothing to fall back from, and what is computed is no condition. A
    // Decimal or a Float under COALESCE loses in SQLite the way its column compares.
    [Test]
    [Arguments("(n ?? 0) > 0")]
    [Arguments("o ?? 0")]
    [Arguments("(o ?? s) == s")]
    [Arguments("(op ?? price) > 0")]
    [Arguments("(op ?? 0) < 5")]
    [Arguments("(of ?? 0) < 5")]
    [Arguments("(of ?? od) <= 0.1")]
    [Arguments("(od ?? of) <= 0.1")]
    [Arguments("(o ?? price) > 0")]
    public async Task A_fallback_that_is_not_one_of_the_rule_is_refused(string check)
    {
        await Assert.That(Ids(check)).Contains("ORM132");
    }

    private static IEnumerable<string> Ids(string check) =>
        GeneratorTestHarness
            .CreateDriver(
                new TestAdditionalText(
                    "schema/app.goql",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"module app\nabstract entity Base {{ {Members} }}\nentity A extending Base {{ rules {{ check({check}) }} }}"
                    )
                )
            )
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult()
            .Diagnostics.Select(x => x.Id);
}
