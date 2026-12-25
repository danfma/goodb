using System;
using System.Globalization;
using System.Linq;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// What a collection named by <c>let</c> costs (026): it is translated again wherever it is used, which binds its
/// constants no more than once and keeps no copy of the names around it.
/// </summary>
public sealed class CollectionLetCostTests
{
    [Test]
    [Arguments(
        "let q = (from t in a.tags where t.label == \"constant\" select t) "
            + "select { x = q.Count(), y = q.Count(), z = q.Any() }"
    )]
    [Arguments(
        "let q = (from t in a.tags select \"constant\") "
            + "select { x = q.Count(v => v != a.title), y = q.Count(v => v != a.title), z = q.Max() }"
    )]
    public async Task A_constant_of_a_named_collection_is_bound_once(string clauses)
    {
        var generated = UnitRun.Generated($"query q() {{ from a in Article {clauses} }}");

        await Assert.That(generated).Contains("__writer.Write(1, \"constant\")");
        await Assert.That(generated).DoesNotContain("__writer.Write(2,");
    }

    // Written apart, two constants are two parameters, as they always were.
    [Test]
    public async Task Two_constants_that_say_the_same_are_two_parameters()
    {
        var generated = UnitRun.Generated(
            "query q() { from a in Article where a.title != \"x\" && a.title != \"x\" select a }"
        );

        await Assert.That(generated).Contains("__writer.Write(2, \"x\")");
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

    private static long Allocated(int count)
    {
        var lets = string.Concat(
            Enumerable
                .Range(0, count)
                .Select(i =>
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"let q{i} = (from t in a.tags select t) "
                    )
                )
        );

        var unit = $"query q() {{ from a in Article {lets} select {{ n = q0.Count() }} }}";
        var before = GC.GetAllocatedBytesForCurrentThread();
        var diagnostics = UnitRun.DiagnosticIds(unit);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        return diagnostics.Length == 0
            ? allocated
            : throw new InvalidOperationException(string.Join(", ", diagnostics));
    }
}
