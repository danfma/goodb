using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>What C# refuses without a cast is a build error (025 FR-003 to FR-006, FR-016 to FR-018).</summary>
public sealed class ArithmeticDiagnosticsTests
{
    [Test]
    [Arguments("a.price * a.rating > 1", "ORM065 '*':")]
    [Arguments("a.price + 1.5 > a.rating + a.price", "ORM065 '+':")]
    [Arguments("a.title - 1 > 0", "ORM065 '-':")]
    [Arguments("a.done + 1 > 0", "ORM065 '+':")]
    [Arguments("a.created - a.created > 0", "ORM065 '-':")]
    [Arguments("-a.title == words", "ORM065 '-':")]
    [Arguments("a.words / 0 > 1", "ORM065 '0':")]
    [Arguments("a.words / -(0) > 1", "ORM065 ")]
    [Arguments("a.words % (0) > 1", "ORM065 '(0)':")]
    [Arguments("a.price / 0.0 > 1", "ORM065 '0.0':")]
    [Arguments("a.rating % 2 > 1", "ORM065 '%':")]
    public async Task An_operation_csharp_refuses_is_located(string predicate, string at)
    {
        var diagnostics = Diagnose(predicate);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith(at);
    }

    [Test]
    [Arguments("a.words + 1 == words")]
    [Arguments("a.words * 1.5 > a.rating")]
    [Arguments("a.price * 1.5 > a.words + a.price")]
    [Arguments("a.rating / 0 > 1")]
    [Arguments("-a.words < 3000000000 - a.words")]
    [Arguments("a.price > a.words % 3 * -a.price")]
    public async Task Numbers_combine_as_in_csharp(string predicate)
    {
        await Assert.That(Diagnose(predicate)).IsEmpty();
    }

    [Test]
    [Arguments("a.words = a.price", "which C# does not convert")]
    [Arguments("a.words = a.words * 1.5", "which C# does not convert")]
    [Arguments("a.words += 1.5", "cannot be added to")]
    [Arguments("a.words -= a.price", "cannot be added to")]
    [Arguments("a.words = a.words + a.rating", "which C# does not convert")]
    [Arguments("a.price = a.price * a.rating", "does not combine without a cast")]
    [Arguments("a.words = a.writer.nick + 1", "takes two numbers")]
    [Arguments("a.title += 1", "cannot be added to")]
    [Arguments("a.created += 1", "cannot be added to")]
    [Arguments("a.writer += n", "can only be replaced")]
    [Arguments("a.created += std::now()", "is not a value to add")]
    public async Task A_value_that_does_not_convert_is_refused(string assignment, string message)
    {
        var diagnostics = Update(assignment);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM065 ");
        await Assert.That(diagnostics[0]).Contains(message);
    }

    [Test]
    [Arguments("a.words = -3000000000", "cannot be a value of the Int")]
    [Arguments("a.words = -1.5", "cannot be a value of the Int")]
    public async Task A_negative_literal_out_of_range_is_refused(string assignment, string message)
    {
        var diagnostics = Update(assignment);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).Contains(message);
    }

    [Test]
    public async Task A_value_that_can_be_null_does_not_go_into_a_required_member()
    {
        var diagnostics = UnitRun.Diagnostics(
            "mutation m(n: Int) { update Article a where a.words == 0 set { a.price += a.rating } }"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
    }

    [Test]
    [Arguments("a.done = a.rating > 1", 1)]
    [Arguments("a.done = !(a.rating > 1)", 1)]
    [Arguments("a.done = a.words > 1 && a.rating > 1", 1)]
    [Arguments("a.done = a.rating in [1]", 1)]
    [Arguments("a.done = (a.rating > 1) ?? false", 0)]
    [Arguments("a.done = a.words > 1", 0)]
    public async Task A_condition_can_be_null_when_an_operand_can(string assignment, int errors)
    {
        var diagnostics = Update(assignment);

        await Assert.That(diagnostics.Length).IsEqualTo(errors);
    }

    [Test]
    public async Task An_insert_takes_the_length_of_a_binding()
    {
        var diagnostics = UnitRun.Diagnostics(
            """
            mutation m(words: Int) {
              with t = (insert Article x { x.words = words; x.title = "t" } returning x.title)
              insert Article a { a.words = t.Length; a.title = "u" }
            }
            """
        );

        await Assert
            .That(diagnostics)
            .DoesNotContain(x => x.Contains("no row to read", StringComparison.Ordinal));
    }

    [Test]
    [Arguments("a.words += 1")]
    [Arguments("a.words = a.words + 1")]
    public async Task An_insert_has_no_row_to_read(string assignment)
    {
        var diagnostics = UnitRun.Diagnostics(
            $$"""
            mutation m(id: Uuid, words: Int, at: DateTime) {
              insert Article a { a.id = id; a.title = "t"; a.price = 1; a.done = true; a.created = at; a.order = 1; a.writer.id = id; {{assignment}} }
            }
            """
        );

        await Assert
            .That(diagnostics)
            .Contains(x => x.Contains("an insert has no row to read", StringComparison.Ordinal));
    }

    private static string[] Diagnose(string predicate) =>
        UnitRun.Diagnostics(
            $"query q(words: Int) {{ from a in Article where {predicate} select a }}"
        );

    private static string[] Update(string assignment) =>
        UnitRun.Diagnostics(
            $"mutation m(n: Int) {{ update Article a where a.words == 0 set {{ {assignment} }} }}"
        );
}
