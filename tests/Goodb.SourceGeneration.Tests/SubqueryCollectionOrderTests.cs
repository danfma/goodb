using System.Linq;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Where the statement says the order of a <c>List</c> (030), in what 026 reads of one.</summary>
public sealed class SubqueryCollectionOrderTests
{
    private const string Schema = """
        module app;

        entity Order {
          id: Long @primary;
          lines: List<Line>(order: position);
        }

        entity Line { id: Long @primary; order: Order; position: Int; price: Int; }

        entity Tag { id: Long @primary; line: Long; name: String; }
        """;

    [Test]
    [Arguments("count(o.lines)")]
    [Arguments("sum(from x in o.lines select x.price)")]
    [Arguments("min(from x in o.lines select x.price)")]
    [Arguments("any(o.lines)")]
    [Arguments("all(from x in o.lines select x.price > 0)")]
    [Arguments("average(from l in o.lines select l.price)")]
    [Arguments("count(from l in o.lines select distinct l.price)")]
    public async Task An_aggregate_over_a_list_orders_nothing(string aggregate)
    {
        var code = Generated($"query q() {{ from o in Order select {{ v = {aggregate} }} }}");

        await Assert.That(code).Contains("SELECT");
        await Assert.That(code).DoesNotContain("ORDER BY");
    }

    [Test]
    public async Task A_query_that_gives_rows_orders_each_column_by_the_list()
    {
        var code = Generated(
            "query q() { from o in Order select { v = (from l in o.lines select { l.id, l.price }) } }"
        );

        await Assert
            .That(code)
            .Contains(
                "array_agg(\"l\".\"price\" ORDER BY \"l\".\"position\" ASC, \"l\".\"id\" ASC)"
            );

        await Assert.That(code).DoesNotContain("row_number");
    }

    // A join can give an element twice, and two rows that are one element have one place in the list and not in the
    // statement, so they are numbered once for every column.
    [Test]
    public async Task A_query_that_joins_numbers_the_rows_of_the_list()
    {
        var code = Generated(
            "query q() { from o in Order select { v = (from l in o.lines join t in Tag on t.line == l.id select { l.id, t.name }) } }"
        );

        await Assert
            .That(code)
            .Contains("row_number() OVER (ORDER BY \"l\".\"position\" ASC, \"l\".\"id\" ASC)");
    }

    private static string Generated(string query)
    {
        var result = GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", $"{Schema}\n\n{query}"))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();

        return result.Diagnostics.Length > 0
            ? string.Join("\n", result.Diagnostics.Select(x => x.ToString()))
            : string.Join("\n", result.GeneratedTrees.Select(x => x.ToString()));
    }
}
