using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Which values a comparison takes together (025 FR-003a).</summary>
public sealed class ComparisonTypeTests
{
    [Test]
    [Arguments("a.price == a.rating", "ORM065")]
    [Arguments("a.rating < a.price", "ORM065")]
    [Arguments("a.price == d", "ORM058")]
    [Arguments("d != a.price", "ORM058")]
    [Arguments("a.price > f", "ORM058")]
    [Arguments("a.price in list", "ORM058")]
    [Arguments("a.price not in list", "ORM058")]
    [Arguments("a.rating in decimals", "ORM058")]
    [Arguments("a.price + 1 > (a.rating ?? 1)", "ORM065")]
    [Arguments("(a.done ? a.rating : a.rating) == a.price", "ORM065")]
    public async Task A_decimal_and_a_real_number_are_not_compared(string predicate, string id)
    {
        var diagnostics = Diagnose(predicate);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith($"{id} ");
    }

    [Test]
    [Arguments("a.price == 1.5")]
    [Arguments("1.5 == a.price")]
    [Arguments("a.price == 1.5 + 0")]
    [Arguments("1.5 + 0 == a.price")]
    [Arguments("-(1.5 + 1) < a.price")]
    [Arguments("(a.done ? 0.1 : 0.5) == a.price")]
    [Arguments("a.price == (a.done ? 0.1 : 0.5)")]
    [Arguments("1.5 + 0 == a.rating")]
    [Arguments("a.price in [1, 2.5]")]
    [Arguments("a.rating in [1, 2.5]")]
    public async Task A_written_value_takes_the_type_of_the_other_side(string predicate)
    {
        await Assert.That(Diagnose(predicate)).IsEmpty();
    }

    // The String of a concatenation is not typed by the Char it is compared with.
    [Test]
    [Arguments("a.words == 1 && c == \"ab\" + a.title")]
    [Arguments("c == a.title + \"ab\"")]
    [Arguments("c == \"x\" + c + a.title")]
    [Arguments("c < (a.done ? \"ab\" : \"c\") + a.title")]
    [Arguments("\"ab\" + a.title == c")]
    public async Task A_text_of_a_concatenation_is_a_string_beside_a_char(string predicate)
    {
        var diagnostics = UnitRun.Diagnostics(
            $"query q(c: Char) {{ from a in Article where {predicate} select a }}"
        );

        await Assert.That(diagnostics).IsEmpty();
    }

    // A refused literal of an assignment is reported where it is written.
    [Test]
    [Arguments("a.words = -3000000000", "-3000000000", "ORM058")]
    [Arguments(
        "a.price = 79228162514264337593543950336",
        "79228162514264337593543950336",
        "ORM047"
    )]
    [Arguments("a.created = 1", "1", "ORM046")]
    public async Task A_refused_literal_of_an_assignment_is_located(
        string assignment,
        string at,
        string id
    )
    {
        var diagnostics = UnitRun.Diagnostics(
            $$"""
            mutation m(id: Uuid) {
              update Article a
              where a.id == id
              set { {{assignment}} }
            }
            """
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith($"{id} '{at}':");
    }

    // The SQLite renderer finds the column of a whole number through the parentheses the author wrote.
    [Test]
    [Arguments("(a.words) == m")]
    [Arguments("((a.words)) == m")]
    [Arguments("m == (a.words)")]
    public async Task A_grouped_column_keeps_its_index_beside_a_decimal(string predicate)
    {
        var generated = UnitRun.Generated(
            $"query q(m: Decimal) {{ from a in Article where {predicate} select a }}"
        );

        await Assert.That(generated).Contains(" = CAST(@p1 AS INTEGER) AND ");
    }

    private static string[] Diagnose(string predicate) =>
        UnitRun.Diagnostics(
            $$"""
            query q(d: Double, f: Float, list: List<Double>, decimals: List<Decimal>) {
              from a in Article
              where {{predicate}}
              select a
            }
            """
        );
}
