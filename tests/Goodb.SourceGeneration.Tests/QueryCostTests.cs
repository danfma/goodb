using System;
using System.Globalization;
using System.Linq;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// What a query costs to plan (026). A collection named by <c>let</c> is translated again wherever it is used, which
/// binds its constants no more than once and keeps no copy of the names around it.
/// </summary>
public sealed class QueryCostTests
{
    [Test]
    [Arguments(
        "let q = (from t in a.tags where t.label == \"constant\" select t); "
            + "select { x = count(q); y = count(q); z = any(q) }"
    )]
    [Arguments(
        "let q = (from t in a.tags select \"constant\"); "
            + "select { x = count(from v in q where v != a.title); y = count(from v in q where v != a.title); z = max(q) }"
    )]
    public async Task A_constant_of_a_named_collection_is_bound_once(string clauses)
    {
        var generated = UnitRun.Generated($"query q() {{ from a in Article {clauses} }}");

        await Assert.That(generated).Contains("__writer.Write(1, \"constant\")");
        await Assert.That(generated).DoesNotContain("__writer.Write(2,");
    }

    [Test]
    public async Task Two_constants_that_say_the_same_are_one_parameter()
    {
        var generated = UnitRun.Generated(
            "query q() { from a in Article where a.title != \"x\" && a.title != \"x\" select a }"
        );

        await Assert.That(generated).Contains("__writer.Write(1, \"x\")");
        await Assert.That(generated).DoesNotContain("__writer.Write(2,");
    }

    // Four times the names allocate far less than the sixteen times that a copy of all of them for each would.
    [Test]
    [NotInParallel]
    public async Task The_memory_of_named_collections_does_not_grow_with_their_square()
    {
        var few = Allocated(1_000);
        var many = Allocated(4_000);

        await Assert.That((double)many / few).IsLessThan(8);
    }

    // Asking each part of a condition about all of its own parts made a query of 512 take seconds.
    [Test]
    [NotInParallel]
    public async Task The_memory_of_a_condition_does_not_grow_with_its_square()
    {
        var few = AllocatedBy(Condition(100));
        var many = AllocatedBy(Condition(400));

        await Assert.That((double)many / few).IsLessThan(8);
    }

    private static string Condition(int count) =>
        $"query q() {{ from a in Article where {string.Join(" && ", Enumerable.Repeat("a.words > 1", count))} select a }}";

    private static long Allocated(int count)
    {
        var lets = string.Concat(
            Enumerable
                .Range(0, count)
                .Select(i =>
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"let q{i} = (from t in a.tags select t); "
                    )
                )
        );

        return AllocatedBy($"query q() {{ from a in Article {lets} select {{ n = count(q0) }} }}");
    }

    private static long AllocatedBy(string unit)
    {
        var before = GC.GetAllocatedBytesForCurrentThread();
        var diagnostics = UnitRun.DiagnosticIds(unit);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        return diagnostics.Length == 0
            ? allocated
            : throw new InvalidOperationException(string.Join(", ", diagnostics));
    }
}
