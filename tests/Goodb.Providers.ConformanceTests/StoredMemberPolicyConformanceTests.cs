using Goodb.Providers.ConformanceTests.Schema.Isolation;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// An index over a computed member under a policy of PostgreSQL (116): <c>COALESCE</c> is not LEAKPROOF, so a role that the
/// policy holds does not search by it, and searches by the column that the table keeps.
/// </summary>
public sealed class StoredMemberPolicyConformanceTests
{
    private static readonly DateTime Noon = new(2026, 5, 1, 12, 0, 0);

    [Test]
    public async Task A_role_that_the_policy_holds_searches_by_the_column()
    {
        await using var school = await SeededAsync();

        var plan = await school.PlanAsync(
            school.ApplicationConnection,
            async x => await x.IsolatedKeptPayments(Noon),
            Noon
        );

        var condition = ConditionOfIndex(plan);

        await Assert.That(plan).Contains("kept_payment_tenant_id_moment_idx");
        await Assert.That(condition).Contains("tenant_id =").Because(plan);
        await Assert.That(condition).Contains("moment =").Because(plan);
        await Assert.That(plan).DoesNotContain("Filter:");
    }

    [Test]
    public async Task Without_the_column_it_searches_by_the_tenant_alone()
    {
        await using var school = await SeededAsync();

        var held = await school.PlanAsync(
            school.ApplicationConnection,
            async x => await x.IsolatedToldPayments(Noon),
            Noon
        );

        await Assert.That(ConditionOfIndex(held)).DoesNotContain("COALESCE").Because(held);
        await Assert.That(held).Contains("Filter: (COALESCE(");

        // The owner, whom no policy holds, searches by it: the policy is all that keeps the role from it.
        var free = await school.PlanAsync(
            school.OwnerConnection,
            async x => await x.IsolatedToldPayments(Noon),
            Noon
        );

        await Assert.That(ConditionOfIndex(free)).Contains("COALESCE(").Because(free);
    }

    [Test]
    public async Task Both_give_the_rows_of_the_tenant()
    {
        await using var school = await SeededAsync();
        await using var session = await school.OpenAsync(IsolatedSchool.North);

        var kept = await session.IsolatedKeptPayments(Noon);
        var told = await session.IsolatedToldPayments(Noon);

        await Assert.That(kept.Select(x => x.Id).Order().SequenceEqual([1, 2])).IsTrue();
        await Assert.That(told.Select(x => x.Id).Order().SequenceEqual([1, 2])).IsTrue();
    }

    private static async Task<IsolatedSchool> SeededAsync()
    {
        var school = await IsolatedSchool.CreateAsync();

        foreach (
            var (tenant, id) in new[] { (IsolatedSchool.North, 1), (IsolatedSchool.South, 101) }
        )
        {
            await using var session = await school.OpenAsync(tenant);
            await session.IsolatedAddPayment(id, Noon, null);
            await session.IsolatedAddPayment(id + 1, Noon.AddDays(-1), Noon);
            await session.IsolatedAddPayment(id + 2, Noon, Noon.AddDays(1));
        }

        return school;
    }

    private static string ConditionOfIndex(string plan) =>
        string.Join('\n', plan.Split('\n').Where(x => x.Contains("Index Cond:")));
}
