using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A check compares a member with a literal of its type, or with a member of a type that compares.</summary>
public sealed class CheckOperandTypeTests
{
    private const string Members = """
        id: Int @primary;
          n: Int; l: Long; f: Float; d: Double; m: Decimal; s: String; c: Char; b: Bool; u: Uuid; u2: Uuid;
          day: Date; time: Time; at: DateTime; wall: LocalDateTime; data: Json; other: Json;
        """;

    [Test]
    [Arguments("n > \"abc\"")]
    [Arguments("n > \"5\"")]
    [Arguments("\"abc\" < n")]
    [Arguments("n != (\"abc\")")]
    [Arguments("m > 0 && d > \"1\"")]
    [Arguments("s > 5")]
    [Arguments("c != -5")]
    [Arguments("b == 1")]
    [Arguments("b != \"true\"")]
    [Arguments("data != 1")]
    public async Task A_literal_of_another_type_is_refused(string check)
    {
        await Assert.That(Ids(check)).IsEquivalentTo(["ORM058"]);
    }

    [Test]
    [Arguments("m != f")]
    [Arguments("m == d")]
    [Arguments("s > n")]
    [Arguments("n == s")]
    [Arguments("(c) < (d)")]
    [Arguments("u == s")]
    [Arguments("b == n")]
    [Arguments("day < at")]
    [Arguments("day < wall")]
    [Arguments("time == s")]
    [Arguments("day == s")]
    [Arguments("data == s")]
    public async Task Members_that_do_not_compare_are_refused(string check)
    {
        await Assert.That(Ids(check)).IsEquivalentTo(["ORM058"]);
    }

    [Test]
    [Arguments("n > 1 && l > -1 && f > 0 && d > 0 && m > 0")]
    [Arguments("n < l && f < d && n <= m && d >= n && m != l")]
    [Arguments("s != c && c != \"a\" && s > \"a\"")]
    [Arguments("u != u2 && day < day && time <= time && at >= at && wall >= wall")]
    [Arguments("data == other && data != \"{}\" && !b && b")]
    public async Task Types_that_compare_are_accepted(string check)
    {
        await Assert.That(Ids(check)).IsEmpty();
    }

    private static IEnumerable<string> Ids(string check) =>
        GeneratorTestHarness
            .CreateDriver(
                new TestAdditionalText(
                    "schema/app.goql",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"module app;\nabstract entity Base {{ {Members} }}\nentity A extending Base {{ rules {{ check({check}); }} }}"
                    )
                )
            )
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult()
            .Diagnostics.Select(x => x.Id);
}
