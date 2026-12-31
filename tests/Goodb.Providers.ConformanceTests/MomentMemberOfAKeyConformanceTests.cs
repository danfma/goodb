using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Agenda;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 093: a member of a time of a key column that a reference holds is read from the row itself, in what a
/// mutation filters by too.
/// </summary>
public sealed class MomentMemberOfAKeyConformanceTests
{
    private static readonly DateTime Old = new(2025, 3, 1, 9, 0, 0);
    private static readonly DateTime New = new(2026, 4, 1, 9, 0, 0);
    private static readonly DateTime Next = new(2027, 5, 1, 9, 0, 0);

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_mutation_filters_by_a_member_of_a_key_column(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await OpenAsync(harness);

        await Assert.That(await session.MoveSlotsOfYear(2025, Next)).IsEqualTo(1);
        await Assert.That(await Years(session)).IsEqualTo("1:2027 2:2026");

        await Assert.That(await session.DropSlotsOfYear(2026)).IsEqualTo(1);
        await Assert.That(await Years(session)).IsEqualTo("1:2027");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_upsert_updates_by_a_member_of_a_key_column(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await OpenAsync(harness);

        await session.PutSlot(1, Next, 4);
        await Assert.That(await Years(session)).IsEqualTo("1:2025 2:2026");

        await session.PutSlot(1, Next, 3);
        await Assert.That(await Years(session)).IsEqualTo("1:2027 2:2026");
    }

    private static async Task<ISession> OpenAsync(ProviderHarness harness)
    {
        var session = await harness.Factory.OpenSessionAsync();

        await session.AddDay(Old);
        await session.AddDay(New);
        await session.AddDay(Next);
        await session.AddSlot(1, Old);
        await session.AddSlot(2, New);

        return session;
    }

    private static async Task<string> Years(ISession session)
    {
        var slots = await session.SlotYears();

        return string.Join(' ', slots.Select(x => $"{x.Id}:{x.Year}"));
    }
}
