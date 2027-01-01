using Goodb.Providers.ConformanceTests.Schema.Isolation;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// An index with a call in its key under a policy of PostgreSQL (#370): a function that is not LEAKPROOF, as
/// <c>lower</c>, may not run before the policy, so its condition is a filter for a role that the policy holds. What the
/// guides say to do instead, a member that holds the value already normalized, is a condition of the index.
/// </summary>
public sealed class IndexCallPolicyConformanceTests
{
    private static readonly Guid North = IsolatedSchool.North;

    private static readonly Guid South = IsolatedSchool.South;

    [Test]
    public async Task A_role_that_the_policy_holds_does_not_seek_by_the_call()
    {
        await using var school = await SeededAsync();

        var plan = await school.PlanAsync(
            school.ApplicationConnection,
            async x => await x.IsolatedSubscribersByCall("ADA@x.org"),
            "ADA@x.org"
        );

        await Assert.That(ConditionOfIndex(plan)).DoesNotContain("lower").Because(plan);
        await Assert.That(plan).Contains("Filter: (lower(");
    }

    [Test]
    public async Task The_owner_of_the_table_seeks_by_the_call()
    {
        await using var school = await SeededAsync();

        var plan = await school.PlanAsync(
            school.OwnerConnection,
            async x => await x.IsolatedSubscribersByCall("ADA@x.org"),
            "ADA@x.org"
        );

        await Assert.That(ConditionOfIndex(plan)).Contains("lower(").Because(plan);
    }

    [Test]
    public async Task A_role_that_the_policy_holds_seeks_by_a_member_that_holds_the_value()
    {
        await using var school = await SeededAsync();

        var plan = await school.PlanAsync(
            school.ApplicationConnection,
            async x => await x.IsolatedSubscribersByMember("ADA@x.org"),
            "ADA@x.org"
        );

        await Assert.That(plan).Contains("subscriber_by_member");
        await Assert.That(ConditionOfIndex(plan)).Contains("email_key").Because(plan);
    }

    // A '??' does not read as a call, and is in the same case (#409).
    [Test]
    public async Task A_role_that_the_policy_holds_does_not_seek_by_a_fallback()
    {
        await using var school = await SeededAsync();
        string[] names = ["Ada@x.org"];

        async Task<string> PlanOfAsync(string connectionString) =>
            await school.PlanAsync(
                connectionString,
                async x => await x.IsolatedSubscribersByFallback(names),
                (object)names
            );

        var held = await PlanOfAsync(school.ApplicationConnection);
        var owned = await PlanOfAsync(school.OwnerConnection);

        await Assert.That(ConditionOfIndex(held)).DoesNotContain("COALESCE").Because(held);
        await Assert.That(held).Contains("Filter: (COALESCE(");
        await Assert.That(ConditionOfIndex(owned)).Contains("COALESCE(").Because(owned);
    }

    [Test]
    public async Task A_role_that_the_policy_holds_reads_the_order_of_a_fallback_from_its_index()
    {
        await using var school = await SeededAsync();

        var plan = await school.PlanAsync(
            school.ApplicationConnection,
            async x => await x.IsolatedSubscribersInOrder()
        );

        await Assert.That(plan).Contains("subscriber_by_fallback").Because(plan);
        await Assert.That(plan).DoesNotContain("Sort").Because(plan);
    }

    [Test]
    public async Task Both_give_the_rows_of_the_tenant()
    {
        await using var school = await SeededAsync();
        await using var north = await school.OpenAsync(North);

        var byCall = await north.IsolatedSubscribersByCall("ADA@x.org");
        var byMember = await north.IsolatedSubscribersByMember("ADA@x.org");

        await Assert.That(byCall.Single().Id).IsEqualTo(1);
        await Assert.That(byMember.Single().Id).IsEqualTo(1);
    }

    private static async Task<IsolatedSchool> SeededAsync()
    {
        var school = await IsolatedSchool.CreateAsync();

        foreach (var (tenant, id) in new[] { (North, 1), (South, 101) })
        {
            await using var session = await school.OpenAsync(tenant);
            await session.IsolatedAddSubscriber(id, "Ada@x.org");
            await session.IsolatedAddSubscriber(id + 1, "bob@x.org");
        }

        return school;
    }

    private static string ConditionOfIndex(string plan) =>
        string.Join('\n', plan.Split('\n').Where(x => x.Contains("Index Cond:")));
}
