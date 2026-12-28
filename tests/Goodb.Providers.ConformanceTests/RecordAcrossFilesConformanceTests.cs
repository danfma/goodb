using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Academic;
using Goodb.Providers.ConformanceTests.Schema.Platform;
using Goodb.Providers.ConformanceTests.Schema.Roster;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A <c>record</c> whose member refers to an entity declared in another file or module (049, 055), on both databases.
/// </summary>
public sealed class RecordAcrossFilesConformanceTests
{
    private static readonly VenueKey Hall = new(1, 10);

    private static readonly VenueKey Other = new(2, 20);

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_record_in_another_file_of_the_same_module_inserts_and_returns_rows(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddVenue(1, 10, "hall");

        var returned = (
            await session.PlaceRemoteShiftsReturning(
                1,
                [
                    new RemotePlacedShift(1, "early", new TimeOnly(8, 0), Hall),
                    new RemotePlacedShift(2, "unassigned", new TimeOnly(12, 0), null),
                ]
            )
        )
            .OrderBy(x => x.Id)
            .ToList();

        await Assert.That(returned.Count).IsEqualTo(2);
        await Assert.That(returned[0].Id).IsEqualTo(1);
        await Assert.That(returned[0].VenueId).IsEqualTo(10);
        await Assert.That(returned[1].Id).IsEqualTo(2);
        await Assert.That(returned[1].VenueId).IsNull();

        var stored = await session.Shifts().ToListAsync();

        await Assert
            .That(string.Join(",", stored.Select(x => $"{x.Id}:{x.Name}:{x.VenueId}")))
            .IsEqualTo("1:early:10,2:unassigned:");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_record_in_another_file_checks_shared_parts_before_sending(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddVenue(1, 10, "hall");

        await using (var transaction = await session.BeginTransactionAsync())
        {
            await Assert
                .That(async () =>
                    await session.PlaceRemoteShiftsReturning(
                        1,
                        [
                            new RemotePlacedShift(1, "good", new TimeOnly(8, 0), Hall),
                            new RemotePlacedShift(2, "wrong", new TimeOnly(9, 0), Other),
                        ]
                    )
                )
                .Throws<SharedPartMismatchException>();

            await session.PlaceRemoteShiftsReturning(
                1,
                [new RemotePlacedShift(3, "kept", new TimeOnly(10, 0), Hall)]
            );

            await transaction.CommitAsync();
        }

        var stored = await session.Shifts().ToListAsync();

        await Assert
            .That(string.Join(",", stored.Select(x => $"{x.Id}:{x.Name}:{x.VenueId}")))
            .IsEqualTo("3:kept:10");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_record_referring_to_another_module_inserts_and_returns_rows(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.OpenMenu(1, "ana", 2026, 1, 10, "soup");

        var returned = (
            await session.AddOperators([
                new NewOperator(2, "bea", new ClassGroupKey(2026, 1)),
                new NewOperator(3, "cid", null),
            ])
        )
            .OrderBy(x => x.Id)
            .ToList();

        await Assert.That(returned.Count).IsEqualTo(2);
        await Assert.That(returned[0].Id).IsEqualTo(2);
        await Assert.That(returned[0].HomeYear).IsEqualTo(2026);
        await Assert.That(returned[0].HomeCode).IsEqualTo(1);
        await Assert.That(returned[1].Id).IsEqualTo(3);
        await Assert.That(returned[1].HomeYear).IsNull();
        await Assert.That(returned[1].HomeCode).IsNull();
    }
}
