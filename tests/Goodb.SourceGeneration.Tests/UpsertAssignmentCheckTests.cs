using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// The update of <c>on conflict</c> refuses what <c>set</c> refuses, with the same diagnostic at the same text: its
/// literals, types, dates and comparisons.
/// </summary>
public sealed class UpsertAssignmentCheckTests
{
    private const string Parameters =
        "id: Uuid, n: Int, d: Decimal, f: Float, at: DateTime, local: LocalDateTime";

    [Test]
    [Arguments("a.words = -3000000000", "ORM058 '-3000000000':")]
    [Arguments("a.words = \"1\"", "ORM058")]
    [Arguments("a.words = d", "ORM058")]
    [Arguments(
        "a.price = 79228162514264337593543950336",
        "ORM047 '79228162514264337593543950336':"
    )]
    [Arguments("a.created = 1", "ORM046 '1':")]
    [Arguments("a.created = \"2024-01-31T10:00:00\"", "ORM046")]
    [Arguments("a.created = local", "ORM048")]
    [Arguments("a.words = std::now()", "ORM058")]
    [Arguments("a.words = d == f ? 1 : 2", "ORM065")]
    [Arguments("a.words = a.created == local ? 1 : 2", "ORM048")]
    [Arguments("a.words = a.created == \"yesterday\" ? 1 : 2", "ORM271")]
    [Arguments("a.words = a.words + d", "ORM065")]
    [Arguments("a.words = n == n ? 1 : 2", "ORM070")]
    [Arguments("a.words = words + 1", "ORM024")]
    public async Task The_update_of_a_conflict_is_checked_as_set_is(
        string assignment,
        string expected
    )
    {
        var set = UnitRun.Diagnostics(
            $"mutation m({Parameters}) {{ update Article a where a.id == id set {{ {assignment} }} }}"
        );

        var conflict = UnitRun.Diagnostics(
            $"mutation m({Parameters}) {{ insert Article a matched by a.id {{ a.id = id; a.title = \"t\"; a.words = n; a.price = d; a.done = false; a.created = at; a.order = n; a.writer.id = id }} else update {{ {assignment} }} }}"
        );

        await Assert.That(set.Length).IsEqualTo(1);
        await Assert.That(set[0]).StartsWith(expected);
        await Assert.That(conflict).IsEquivalentTo(set);
    }
}
