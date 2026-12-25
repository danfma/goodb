using System.Globalization;
using Goodb.Providers.ConformanceTests.Schema.Store;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Where the parts of feature 026 meet each other, on every provider.</summary>
public sealed class SubqueryEdgeConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_condition_keeps_its_when_around_a_query(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        var all = await session.GuardedAfterAQuery().ToListAsync();
        var from = await session.GuardedAfterAQuery(least: 2).ToListAsync();
        var coded = await session.GuardedAfterAQuery(prefix: "Z").ToListAsync();

        // The value after the query in parentheses is bound only with its clause, which goes as a whole.
        var none = await session.GuardedAfterANestedWhere().ToListAsync();
        var above = await session.GuardedAfterANestedWhere(least: 2).ToListAsync();

        await Assert.That(string.Join(",", none.Select(x => x.Id))).IsEqualTo("1,2,3");
        await Assert.That(string.Join(",", above.Select(x => x.Id))).IsEqualTo("2");
        await Assert.That(string.Join(",", all.Select(x => x.Id))).IsEqualTo("1,2,3");
        await Assert.That(string.Join(",", from.Select(x => x.Id))).IsEqualTo("2");
        await Assert.That(string.Join(",", coded.Select(x => x.Id))).IsEqualTo("2");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Aliases_and_paths_through_references_do_not_hide_each_other(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        var named = await session.NamedLikeReferences(50m).ToListAsync();

        await Assert
            .That(string.Join("|", named.Select(x => $"{x.Id}{x.A}{x.B}{x.Others}")))
            .IsEqualTo("1adaada4|2adaada4|3adaada4|5adaada4");

        var through = await session.ThroughAReference().ToListAsync();

        await Assert
            .That(
                string.Join(
                    "|",
                    through.Select(x =>
                        $"{x.Id} {x.Siblings} {string.Join(",", x.Bigger)} {x.HowMany}"
                    )
                )
            )
            .IsEqualTo("1 4 2 1|2 4  0|3 4 1,2 2|5 4 1,2,3 3");

        var busy = await session.Uncorrelated().ToListAsync();

        await Assert
            .That(string.Join("|", busy.Select(x => $"{x.Name} {x.Biggest}")))
            .IsEqualTo("ada 4|bob 4");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Pages_inside_queries_and_around_joins_apply_in_order(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        var pages = await session.AnyOfAPage(5).ToListAsync();

        await Assert
            .That(
                string.Join(
                    "|",
                    pages.Select(x =>
                        $"{x.Id} {x.FirstIsCheap} {x.Later} {string.Join(",", x.After)}"
                    )
                )
            )
            .IsEqualTo("1 False 3 3,2|2 False 0 4|3 False 0 ");

        var joined = await session.JoinThenChildren(3).ToListAsync();

        await Assert
            .That(
                string.Join(
                    "|",
                    joined.Select(x => $"{x.Id} {x.Owner} {x.N} {string.Join(",", x.Ids)}")
                )
            )
            .IsEqualTo("1 ada 4 1,2,3,5|2 ada 4 1,2,3,5|3 ada 4 1,2,3,5");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_sum_beyond_its_type_fails(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);
        await session.AddOrder(6, 2, 1m, int.MaxValue, new DateOnly(2026, 1, 1), "M");

        await Assert
            .That(async () => await session.OverflowingSum().ToListAsync())
            .Throws<Exception>();
    }

    // Read by a condition alone, the sum is not read as an Int by anything.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_sum_beyond_its_type_fails_in_a_condition(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);
        await session.AddOrder(6, 2, 1m, int.MaxValue, new DateOnly(2026, 1, 1), "M");

        await Assert
            .That(async () => await session.CustomersWithManyItems().ToListAsync())
            .Throws<Exception>();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Decimal_aggregates_keep_every_digit(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);
        var day = new DateOnly(2026, 1, 1);

        // Beyond what a double tells apart, and two writings of one number.
        await session.AddOrder(6, 3, 12345678901234567.01m, 1, day, "M");
        await session.AddOrder(7, 3, 12345678901234567.02m, 1, day, "M");
        await session.AddOrder(8, 3, 12345678901234567.020m, 1, day, "M");

        var rows = await session.DecimalExtremes().ToListAsync();

        var written = rows.Select(x =>
            FormattableString.Invariant(
                $"{x.Sum:0.############} {x.Average:0.############} {x.Least:0.############} {x.Most:0.############} {x.DistinctTotals.Count}"
            )
        );

        await Assert
            .That(string.Join("|", written))
            .IsEqualTo(
                "30.7 7.675 0.1 20.2 4"
                    + "|100 100 100 100 1"
                    + "|37037036703703701.05 12345678901234567.01666666667 12345678901234567.01 12345678901234567.02 2"
            );
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Real_values_and_nothing_are_aggregated(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        var rows = await session.RealValues().ToListAsync();

        // No order has a weight: the sum of nothing is zero, and there is no mean and no greatest.
        await Assert
            .That(
                string.Join(
                    "|",
                    rows.Select(x => FormattableString.Invariant($"{x.Sum} {x.Mean} {x.Top}"))
                )
            )
            .IsEqualTo("0  |0  |0  ");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_named_query_is_read_wherever_it_is_used(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        var rows = await session.CodesOf(2).ToListAsync();

        await Assert
            .That(
                string.Join(
                    "|",
                    rows.Select(x =>
                        $"{x.Name} {string.Join(",", x.Codes.Select(c => c ?? "-").Order())} {x.Coded}"
                    )
                )
            )
            .IsEqualTo("ada -,A,B 2|bob Z 1");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_parameter_inside_a_collection_is_bound_in_a_composed_command(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        var rows = await session.Above(3, id: 2).ToListAsync();

        await Assert
            .That(
                string.Join(
                    "|",
                    rows.Select(x =>
                        $"{x.Id} {string.Join(",", x.Plain)} {string.Join(",", x.Ordered)} {x.Count}"
                    )
                )
            )
            .IsEqualTo("2 4 4 1|3   0");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_value_is_computed_over_a_join_on_another_value(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        var rows = await session.ValueOverAJoin().ToListAsync();

        // Only order 1 has twice its quantity equal to the key of a customer.
        await Assert
            .That(string.Join("|", rows.Select(x => $"{x.A} {x.B} {x.C}")))
            .IsEqualTo("3 3 2");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Any_of_a_page_of_distinct_values_counts_each_value_once(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        // Ada's codes are none, A, A and B: the third distinct one is B, and there is no fourth.
        var third = await session.AnyDistinct(2).ToListAsync();
        var fourth = await session.AnyDistinct(3).ToListAsync();

        await Assert.That(third[0].Second).IsTrue();
        await Assert.That(fourth[0].Second).IsFalse();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task No_row_of_a_key_of_two_members_is_told(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);
        await session.AddSlot(1, 9, "taken");

        var rows = await session.CustomersWithoutASlot().ToListAsync();

        await Assert.That(string.Join(",", rows.Select(x => x.Id))).IsEqualTo("2,3");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_when_around_a_value_leaves_its_condition_out(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        var all = await session.GuardedAroundAValue().ToListAsync();
        var from = await session.GuardedAroundAValue(least: 2).ToListAsync();
        var upTo = await session.GuardedAroundAValue(most: 18).ToListAsync();
        var both = await session.GuardedAroundAValue(2, 18).ToListAsync();
        var fixedOnly = await session.GuardedAfterAFixedCondition().ToListAsync();
        var andFrom = await session.GuardedAfterAFixedCondition(4).ToListAsync();

        await Assert.That(string.Join(",", all.Select(x => x.Id))).IsEqualTo("1,2,3,4,5");
        await Assert.That(string.Join(",", from.Select(x => x.Id))).IsEqualTo("2,3,4,5");
        await Assert.That(string.Join(",", upTo.Select(x => x.Id))).IsEqualTo("1,2,3");
        await Assert.That(string.Join(",", both.Select(x => x.K))).IsEqualTo("6,9");
        await Assert.That(string.Join(",", fixedOnly.Select(x => x.Id))).IsEqualTo("1,2,3,4,5");
        await Assert.That(string.Join(",", andFrom.Select(x => x.Id))).IsEqualTo("4,5");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_when_on_either_side_of_a_page_opens_its_own_conditions(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        var all = await session.GuardedAroundAPage().ToListAsync();
        var from = await session.GuardedAroundAPage(least: 2).ToListAsync();
        var upTo = await session.GuardedAroundAPage(most: 2).ToListAsync();
        var both = await session.GuardedAroundAPage(2, 3).ToListAsync();

        await Assert.That(string.Join(",", all.Select(x => x.Id))).IsEqualTo("1,2,3,4");
        await Assert.That(string.Join(",", from.Select(x => x.Id))).IsEqualTo("2,3,4,5");
        await Assert.That(string.Join(",", upTo.Select(x => x.Id))).IsEqualTo("1,2");
        await Assert.That(string.Join(",", both.Select(x => x.Id))).IsEqualTo("2,3");
    }
}

/// <summary>Names of the query that are the same alias in the statement (026).</summary>
public sealed class SubqueryAliasConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_named_query_read_inside_itself_keeps_its_two_rows_apart(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        var rows = await session.CodesThatDiffer().ToListAsync();

        // Only Ada has two codes.
        await Assert.That(string.Join(",", rows.Select(x => x.Id))).IsEqualTo("1");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_value_read_inside_itself_is_computed_for_each_row(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        var rows = await session.ValuesThatDiffer().ToListAsync();

        // Only Ada has two quantities.
        await Assert.That(string.Join(",", rows.Select(x => x.Id))).IsEqualTo("1");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Values_whose_names_differ_in_case_are_two(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        var rows = await session.ValuesThatDifferInCase().ToListAsync();

        await Assert
            .That(string.Join("|", rows.Select(x => $"{x.A} {x.B}")))
            .IsEqualTo("2 3|4 6|6 9");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_named_query_means_what_it_meant_where_it_was_named(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        var lambdas = await session.NamedBeforeALambda().ToListAsync();
        var joined = await session.NamedBeforeAJoin().ToListAsync();

        await Assert
            .That(string.Join("|", lambdas.Select(x => $"{x.Id} {x.N} {x.M}")))
            .IsEqualTo("1 3 3|2 1 1|3 0 0");

        await Assert
            .That(string.Join("|", joined.Select(x => $"{x.Id} {x.N}")))
            .IsEqualTo("1 3|2 1");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_join_inside_a_query_hides_no_join_around_it(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        var named = await session.NamedWithAJoinBeforeAJoin().ToListAsync();
        var values = await session.ValueOfAJoinBesideALambda().ToListAsync();

        await Assert
            .That(string.Join("|", named.Select(x => $"{x.Id} {x.N}")))
            .IsEqualTo("1 2|2 0");

        await Assert
            .That(string.Join("|", values.Select(x => $"{x.Id} {x.N}")))
            .IsEqualTo("1 2|2 0|3 0");

        var any = await session.AnyOverAValueOfAJoin().ToListAsync();

        await Assert
            .That(string.Join("|", any.Select(x => $"{x.Id} {x.A}")))
            .IsEqualTo("1 True|2 False|3 False");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_member_is_named_like_a_row(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        var rows = await session.MembersNamedLikeRows().ToListAsync();

        await Assert
            .That(
                string.Join(
                    "|",
                    rows.Select(x => $"{string.Join(",", x.C)} {string.Join(",", x.P)}")
                )
            )
            .IsEqualTo("1,2,3,5 1,2,3,5|4 4");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Names_that_differ_in_case_only_are_two_rows(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        var rows = await session.AliasesThatDifferInCase(2).ToListAsync();

        await Assert.That(string.Join(",", rows.Select(x => x.Id))).IsEqualTo("1,2,3");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_page_inside_reads_a_reference_of_the_row_outside(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAccountsAsync(session);

        var listed = await session.ValueOfAReferenceReadByAPageInside().ToListAsync();

        await Assert
            .That(string.Join("|", listed.Select(x => $"{x.Id} {string.Join(",", x.N)}")))
            .IsEqualTo("1 2|2 4|3 ");

        var counted = await session.CountOfAPageInsideBesideACollection().ToListAsync();

        await Assert
            .That(string.Join("|", counted.Select(x => $"{x.Id} {x.N} {string.Join(",", x.All)}")))
            .IsEqualTo("1 1 1,2,3|2 1 4,5|3 0 ");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_value_read_twice_follows_the_reference_it_reads(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAccountsAsync(session);

        var selected = await session.ValueReadTwiceBesideItsReference().ToListAsync();

        await Assert
            .That(
                string.Join(
                    "|",
                    selected.Select(x => $"{x.Id} {x.A} {x.B} {x.Code} {string.Join(",", x.All)}")
                )
            )
            .IsEqualTo("1 n! n! n 1,2,3|2 s! s! s 4,5|3 n! n! n ");

        var ordered = await session.ValueReadTwiceOfTheReferenceOrderedBy().ToListAsync();

        await Assert
            .That(
                string.Join(
                    "|",
                    ordered.Select(x => $"{x.Id} {x.A:0} {x.B:0} {string.Join(",", x.All)}")
                )
            )
            .IsEqualTo("1 6 6 1,2,3|3 6 6 |2 51 51 4,5");
    }
}
