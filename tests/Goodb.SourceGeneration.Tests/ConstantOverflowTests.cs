using System.Globalization;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// A computation over whole literals that leaves the type it is computed in is a build error, as in C# (CS0220):
/// PostgreSQL would refuse to run it. CheckWideningConformanceTests runs the ones that are accepted.
/// </summary>
public sealed class ConstantOverflowTests
{
    [Test]
    [Arguments("n > 2000000000 * 2", "Int")]
    [Arguments("n > 2147483647 + 1", "Int")]
    [Arguments("n > -2147483648 - 1", "Int")]
    [Arguments("n > (-2147483647 - 1) / -1", "Int")]
    [Arguments("n == (1 | 2147483647) + 1", "Int")]
    [Arguments("n > ~2147483647 - 1", "Int")]
    [Arguments("b + 2000000000 * 2 > 0", "Int")]
    [Arguments("2000000000 * 2 > 0", "Int")]
    [Arguments("2000000000 * 2 > n", "Int")]
    [Arguments("2000000000 * 2 + big > 0", "Int")]
    [Arguments("big > 9223372036854775807 + 1", "Long")]
    [Arguments("big > 4000000000 * 4000000000", "Long")]
    // What a check cannot compute in, a Decimal or a Float, is not why these are refused: C# computes them in Int.
    [Arguments("price >= 2000000000 * 2", "Int")]
    [Arguments("price >= +(2000000000 * 2)", "Int")]
    // Beside a Double, the inner step fits an Int and stays one, and so does what is computed from it.
    [Arguments("d < 1000000000 * 2 * 2", "Int")]
    public async Task A_check_refuses_a_computation_that_overflows(string check, string type)
    {
        var diagnostics = Check(check);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM132 ");
        await Assert.That(diagnostics[0]).Contains($"beyond the range of {type}");
    }

    // Each is computed in a type that holds it: that of the other side, as the SQL states where it has to.
    [Test]
    [Arguments("big < 2000000000 * 2")]
    [Arguments("2000000000 * 2 > big")]
    [Arguments("big + 2000000000 * 2 > 0")]
    [Arguments("d < 2000000000 * 2")]
    [Arguments("n < 2147483647 + 0")]
    [Arguments("big < 9223372036854775807 - 1")]
    // C# computes this remainder, and so do both databases.
    [Arguments("n > (-2147483647 - 1) % -1")]
    public async Task A_check_keeps_a_computation_that_fits_its_type(string check)
    {
        await Assert.That(Check(check)).IsEmpty();
    }

    [Test]
    [Arguments("price >= -(-2147483647 - 1)", "Int")]
    [Arguments("d < -(-2147483647 - 1)", "Int")]
    [Arguments("n > -(-2147483648)", "Int")]
    [Arguments("n > - -2147483648", "Int")]
    [Arguments("big > -(-9223372036854775808)", "Long")]
    [Arguments("n > -(2000000000) * 2", "Int")]
    public async Task A_check_refuses_a_sign_that_overflows(string check, string type)
    {
        var diagnostics = Check(check);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM132 ");
        await Assert.That(diagnostics[0]).Contains($"beyond the range of {type}");
    }

    [Test]
    [Arguments("big > -(-2147483648)")]
    [Arguments("n > -(2147483647)")]
    public async Task A_check_keeps_a_sign_that_fits_its_type(string check)
    {
        await Assert.That(Check(check)).IsEmpty();
    }

    [Test]
    [Arguments("query q() { from e in Row where e.n > 2000000000 * 2 select e }")]
    [Arguments("query q() { from e in Row where e.n > -(-2147483647 - 1) select e }")]
    [Arguments("mutation m() { update Row r where r.n > 2000000000 * 2 set { r.n = 1 } }")]
    [Arguments("mutation m() { delete Row r where r.n > 2000000000 * 2 }")]
    [Arguments("mutation m() { update Row r where r.id == 1 set { r.n = 2000000000 * 2 } }")]
    [Arguments("mutation m() { update Row r where r.id == 1 set { r.n += 2000000000 * 2 } }")]
    [Arguments("mutation m() { insert Row r { r.id = 2000000000 * 2 } }")]
    public async Task A_condition_and_an_assignment_refuse_a_computation_that_overflows(string unit)
    {
        await RefusedInUnit(unit);
    }

    [Test]
    [Arguments("query q() { from e in Row order by e.n + 2000000000 * 2 select e }")]
    [Arguments("query q() { from e in Row order by e.id > 0 ? 2000000000 * 2 : 0 select e }")]
    [Arguments("query q() { from e in Row select { x = 2000000000 * 2 } }")]
    [Arguments("query q() { from e in Row select { x = e.n ?? 2000000000 * 2 } }")]
    [Arguments("query q() { from e in Row select { x = -(-2147483647 - 1) } }")]
    [Arguments("query q() { from e in Row where e.n in [1] && e.n > 2000000000 * 2 select e }")]
    [Arguments(
        "mutation m() { insert Row r matched by r.id { r.id = 1 } else update { r.n = 2000000000 * 2 } }"
    )]
    public async Task Every_other_place_of_a_unit_refuses_a_computation_that_overflows(string unit)
    {
        await RefusedInUnit(unit);
    }

    [Test]
    [Arguments("query q() { from e in Row where e.big > 2000000000 * 2 select e }")]
    [Arguments("query q() { from e in Row where e.d > 2000000000 * 2 select e }")]
    [Arguments("query q() { from e in Row where e.price > 2000000000 * 2 select e }")]
    [Arguments("query q() { from e in Row where e.s > 200 * 200 select e }")]
    [Arguments("query q() { from e in Row select { x = e.big + 2000000000 * 2 } }")]
    [Arguments("mutation m() { update Row r where r.id == 1 set { r.big = 2000000000 * 2 } }")]
    [Arguments("mutation m() { update Row r where r.id == 1 set { r.big += 2000000000 * 2 } }")]
    // What the diagnostic says to write instead.
    [Arguments("query q() { from e in Row select { x = 4000000000 } }")]
    [Arguments("query q() { from e in Row where e.big > 4000000000 select e }")]
    public async Task A_unit_keeps_a_computation_that_fits_its_type(string unit)
    {
        await Assert.That(Units(unit)).IsEmpty();
    }

    [Test]
    [Arguments("n > 1 / (1 - 1)", "e.n > 1 / (1 - 1)")]
    [Arguments("n % (2 - 2) == 0", "e.n % (2 - 2) == 0")]
    [Arguments("big / (1 & 2) == 0", "e.big / (3 * 0) == 0")]
    public async Task A_divisor_computed_to_be_zero_is_refused(string check, string predicate)
    {
        var ofCheck = Check(check);
        var ofUnit = Units($"query q() {{ from e in Row where {predicate} select e }}");

        await Assert.That(ofCheck.Single()).StartsWith("ORM132 ");
        await Assert.That(ofCheck[0]).Contains("a division by zero has no value");
        await Assert.That(ofUnit.Single()).StartsWith("ORM065 ");
        await Assert.That(ofUnit[0]).Contains("a division by zero has no value");
    }

    private static async Task RefusedInUnit(string unit)
    {
        var diagnostics = Units(unit);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM065 ");
        await Assert.That(diagnostics[0]).Contains("beyond the range of Int");
    }

    private static string[] Check(string expression) =>
        Diagnose(
            $$"""
            abstract entity Base {
              id: Int @primary;
              b: Byte; s: Short; n: Int; big: Long; d: Double; price: Decimal;
            }

            entity Sample extending Base {
              rules {
                check({{expression}});
              }
            }
            """
        );

    private static string[] Units(string unit) =>
        Diagnose(
            $$"""
            entity Row {
              id: Int @primary;
              s: Short?; n: Int?; big: Long?; d: Double?; price: Decimal?;
            }

            {{unit}}
            """
        );

    private static string[] Diagnose(string declarations) =>
        [
            .. GeneratorTestHarness
                .CreateDriver(
                    new TestAdditionalText("schema/app.goql", "module app;\n\n" + declarations)
                )
                .RunGenerators(CSharpCompilation.Create("Tests"))
                .GetRunResult()
                .Diagnostics.Select(x => $"{x.Id} {x.GetMessage(CultureInfo.InvariantCulture)}"),
        ];
}
