using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// The SQL of PostgreSQL for a value that it reads more than once (#369): a subquery that is not pulled up where a query
/// stands in the value, and the one of before where none does.
/// </summary>
public sealed class QueryReadOnceTests
{
    [Test]
    [Arguments("sum(from b in Article where b.order == a.order select b.price)", "v")]
    [Arguments("average(from b in Article where b.order == a.order select b.price)", "v")]
    [Arguments("a.price - sum(from b in Article select b.price)", "v")]
    [Arguments("any(from t in Tag where t.article.id == a.id) ? a.price * 2 : a.price", "v")]
    [Arguments("max(from b in Article where b.order == a.order select b.title) as Int", "__t")]
    public async Task A_query_in_the_value_is_kept_in_its_subquery(string value, string name)
    {
        await Assert.That(UnitRun.Diagnostics(Query(value))).IsEmpty();
        await Assert
            .That(UnitRun.Generated(Query(value)))
            .Contains($" AS \"{name}\" OFFSET 0) AS ");
    }

    [Test]
    [Arguments("a.price * 2", "v")]
    [Arguments("a.title as Int", "__t")]
    public async Task A_value_without_a_query_has_the_sql_of_before(string value, string name)
    {
        var generated = UnitRun.Generated(Query(value));

        await Assert.That(generated).Contains($" AS \"{name}\") AS ");
        await Assert.That(generated).DoesNotContain("OFFSET 0");
    }

    [Test]
    public async Task The_sum_of_a_group_has_the_sql_of_before()
    {
        var generated = UnitRun.Generated(
            "query q() { from a in Article group a by a.order into g select { g.order; n = sum(from x in g select x.price) } }"
        );

        await Assert.That(generated).Contains(" AS \"v\") AS ");
        await Assert.That(generated).DoesNotContain("OFFSET 0");
    }

    private static string Query(string value) =>
        $"query q() {{ from a in Article select {{ a.id; n = {value} }} }}";
}
