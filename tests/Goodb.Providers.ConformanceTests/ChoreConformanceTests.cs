using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Chores;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Both databases answer as the specs say: types as in C#, NULL as in SQL.</summary>
public sealed class ChoreConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_alias_named_as_a_reference_still_reads_the_reference(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        await Expect(session.ChoresOfOwnerNamed("bia"), "3");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_bound_or_literal_text_ends_with_a_member(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        await Expect(session.ChoresEndingTheText("my notes"), "1");
        await Expect(session.ChoresEndingTheText("NOTES"), "");
        await Expect(session.ChoresEndingALiteral(), "1,2");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_computed_integer_meets_a_Decimal_with_all_its_digits(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        await Expect(session.ChoresPricedAsStocked(), "2");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_negated_condition_two_references_away_keeps_the_rows_with_none(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);
        await session.SetReviewer(1, 1);
        await session.SetReviewer(2, 2);

        var deleted = await session.DeleteUnlessReviewedByTeam("core");

        await Assert.That(deleted).IsEqualTo(1);
        await Expect(session.AllChores(), "1,3");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Bound_values_are_computed_with(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddChain(10, "ops");

        var teams = await session.AllTeams().ToListAsync();

        await Assert
            .That(string.Join(",", teams.Select(x => $"{x.Id}:{x.Name}")))
            .IsEqualTo("10:ops,11:ops!,22:ops?");
    }

    // Team 1 "core" holds ana (1); team 2 "web" holds bia (2). Chore 3 is bia's, and chores 1 and 2 are ana's.
    private static async Task SeedAsync(ISession session)
    {
        await session.AddTeam(1, "core");
        await session.AddTeam(2, "web");
        await session.AddMember(1, "ana", 1);
        await session.AddMember(2, "bia", 2);
        await session.AddChore(1, "notes", 1, 1.0000000000000000001m, 1);
        await session.AddChore(2, "release notes", 2, 2.00m, 1);
        await session.AddChore(3, "Notes", 30, 3m, 2);
    }

    private static async Task Expect(IAsyncEnumerable<Chore> chores, string ids) =>
        await Assert
            .That(string.Join(",", (await chores.ToListAsync()).Select(x => x.Id)))
            .IsEqualTo(ids);
}
