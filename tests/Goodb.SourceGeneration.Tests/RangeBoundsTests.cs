namespace Goodb.SourceGeneration.Tests;

/// <summary>A <c>@range</c> whose least is over its most holds no row, and is refused as <c>@length(3, 2)</c> is.</summary>
public sealed class RangeBoundsTests
{
    [Test]
    [Arguments("a: Int @range(5, 1);")]
    [Arguments("a: Int @range(-1, -5);")]
    [Arguments("a: Long @range(10, 9);")]
    [Arguments("a: Decimal @range(10, 9);")]
    [Arguments("a: Decimal @range(\"10.5\", \"9.5\");")]
    [Arguments("a: Decimal @range(1e2, 99);")]
    [Arguments("a: Double @range(1e300, 1e299);")]
    [Arguments("a: Double @range(1.5e-3, 1.4e-3);")]
    [Arguments("a: Date @range(\"2025-01-01\", \"2024-12-31\");")]
    [Arguments("a: Time @range(\"10:00\", \"09:59:59\");")]
    [Arguments("a: DateTime @range(\"2025-01-01T01:00:00Z\", \"2025-01-01T01:30:00+01:00\");")]
    [Arguments("a: LocalDateTime @range(\"2025-01-01T10:00:00\", \"2025-01-01T09:00:00\");")]
    public async Task A_least_over_the_most_is_refused(string member)
    {
        await Assert.That(Reported(member)).IsEquivalentTo(["ORM118"]);
    }

    [Test]
    [Arguments("a: Int @range(5, 5);")]
    [Arguments("a: Int @range(2, 10);")]
    [Arguments("a: Decimal @range(9, 10);")]
    [Arguments("a: Decimal @range(\"9\", 10.0);")]
    [Arguments("a: Double @range(1e-3, 2e-3);")]
    [Arguments("a: Date @range(\"2024-12-31\", \"2025-01-01\");")]
    // The same instant, written with two offsets.
    [Arguments("a: DateTime @range(\"2025-01-01T01:00:00Z\", \"2025-01-01T02:00:00+01:00\");")]
    public async Task Bounds_in_order_or_equal_are_accepted(string member)
    {
        await Assert.That(Reported(member)).IsEmpty();
    }

    [Test]
    public async Task A_scalar_is_refused_too()
    {
        var diagnostics = UnitRun.DiagnosticIds(
            "scalar Code extending Int @range(5, 1);\nentity T { id: Uuid @primary; a: Code; }"
        );

        await Assert.That(diagnostics).IsEquivalentTo(["ORM118"]);
    }

    private static string[] Reported(string member) =>
        UnitRun.DiagnosticIds($"entity T {{ id: Uuid @primary; {member} }}");
}
