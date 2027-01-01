using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Precedence;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A computed member is one value wherever another expression reads it, on every provider (#355).</summary>
public sealed class PrecedenceConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_minus_negates_the_whole_member(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        var row = (await session.Negated())[0];

        await Assert.That(row.Sum).IsEqualTo(-3);
        await Assert.That(row.Mean).IsEqualTo(-1.5);
        await Assert.That(row.Net).IsEqualTo(-3m);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_division_and_a_modulo_take_the_whole_member(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        var row = (await session.Divided())[0];

        // 24 / (8 / 2) and 24 / (6 / 2); 100 / (5 * 3) and 100 / (2 * 1).
        await Assert.That(row.Ratio).IsEqualTo(14d);
        await Assert.That(row.Part).IsEqualTo(56L);
        await Assert.That(row.Rest).IsEqualTo(10L);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_subtraction_and_a_product_take_the_whole_member(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        var row = (await session.Subtracted())[0];

        await Assert.That(row.Same).IsEqualTo(4);
        await Assert.That(row.Wider).IsEqualTo(197L);
        await Assert.That(row.Real).IsEqualTo(38d);
        await Assert.That(row.Times).IsEqualTo(240d);
        await Assert.That(row.Negated).IsEqualTo(-240d);
        await Assert.That(row.Exact).IsEqualTo(4m);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_condition_is_one_value_under_another(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedConditionsAsync(session);

        var row = (await session.Conditions())[0];

        // (low > high, open, paid): (yes, yes, null), (yes, no, null), (no, yes, yes), (no, no, no),
        // (no, no, null).
        await Assert.That(row.Neither).IsEqualTo(2);
        await Assert.That(row.Both).IsEqualTo(2);
        await Assert.That(row.LeftEqual).IsEqualTo(4);
        await Assert.That(row.RightEqual).IsEqualTo(4);
        await Assert.That(row.RightClosed).IsEqualTo(0);
        await Assert.That(row.RightMore).IsEqualTo(2);
        await Assert.That(row.Chosen).IsEqualTo(2);
        await Assert.That(row.Unknown).IsEqualTo(3);
        await Assert.That(row.Unsettled).IsEqualTo(2);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_condition_is_one_value_in_a_list(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedConditionsAsync(session);

        var all = (await session.ClosedIn([true, false]))[0];
        var none = (await session.ClosedIn([]))[0];

        await Assert.That(all.Closed).IsEqualTo(5);
        await Assert.That(all.Either).IsEqualTo(5);
        await Assert.That(none.Closed).IsEqualTo(0);
        await Assert.That(none.Either).IsEqualTo(0);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_let_and_a_member_of_a_source_are_one_value(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        var named = await session.Named();
        var ofSource = await session.OfSource();
        var nested = (await session.OfNested())[0];

        await Assert
            .That(string.Join("|", named.Select(x => $"{x.Negated}:{x.Ratio}:{x.Neither}")))
            .IsEqualTo("-2:6:False|-1:8:False");

        await Assert
            .That(string.Join("|", ofSource.Select(x => $"{x.Negated}:{x.Ratio}:{x.Neither}")))
            .IsEqualTo("-2:6:False|-1:8:False");

        await Assert.That(nested.Negated).IsEqualTo(-3);
        await Assert.That(nested.Ratio).IsEqualTo(14d);
        await Assert.That(nested.NamedNegated).IsEqualTo(-3);
        await Assert.That(nested.NamedRatio).IsEqualTo(14d);
        await Assert.That(nested.NamedNeither).IsEqualTo(0);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task All_is_one_value_in_a_list_and_beside_a_condition(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedConditionsAsync(session);

        var rows = await session.AllOf([true, false]);

        await Assert.That(rows.Count).IsEqualTo(5);
        await Assert.That(rows.All(x => x.Listed)).IsTrue();
        await Assert.That(rows.All(x => x.Equal)).IsTrue();
        await Assert.That(rows.Any(x => x.Other)).IsFalse();
    }

    private static async Task SeedAsync(ISession session)
    {
        await session.AddReading(1, 1, 5, 3, 100L, 8f, 2f, 24d, 5m, 3m, true, null);
        await session.AddReading(2, 1, 2, 1, 100L, 6f, 2f, 24d, 2m, 1m, true, null);
    }

    private static async Task SeedConditionsAsync(ISession session)
    {
        await AddCondition(session, 1, isMore: true, isOpen: true, isPaid: null);
        await AddCondition(session, 2, isMore: true, isOpen: false, isPaid: null);
        await AddCondition(session, 3, isMore: false, isOpen: true, isPaid: true);
        await AddCondition(session, 4, isMore: false, isOpen: false, isPaid: false);
        await AddCondition(session, 5, isMore: false, isOpen: false, isPaid: null);
    }

    private static async Task AddCondition(
        ISession session,
        int id,
        bool isMore,
        bool isOpen,
        bool? isPaid
    ) => await session.AddReading(id, 1, isMore ? 2 : 1, 1, 1L, 1f, 1f, 1d, 1m, 1m, isOpen, isPaid);
}
