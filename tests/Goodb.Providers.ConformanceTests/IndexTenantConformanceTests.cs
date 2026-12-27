using Goodb.Providers.ConformanceTests.Schema.Isolation;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A partial unique index over the tenant of the session (062, 063) under a policy, on PostgreSQL: a conflict never
/// finds or changes the row of another tenant.
/// </summary>
public sealed class IndexTenantConformanceTests
{
    private const string Rows =
        "SELECT CASE WHEN tenant_id::text LIKE '1%' THEN 'north ' ELSE 'south ' END || id || ' ' || name "
        + "FROM isolation.guest ORDER BY tenant_id, id";

    private static readonly Guid North = IsolatedSchool.North;

    private static readonly Guid South = IsolatedSchool.South;

    [Test]
    public async Task An_on_conflict_finds_the_row_of_the_tenant_of_the_session_alone()
    {
        await using var school = await IsolatedSchool.CreateAsync();

        // The pool holds one connection: one session at a time.
        await using (var south = await school.OpenAsync(South))
        {
            await south.IsolatedPutGuest(1, "a@b.c", "south");
        }

        await using var north = await school.OpenAsync(North);
        var claimed = await north.IsolatedClaimGuest(1, "a@b.c", "north");
        var claimedAgain = await north.IsolatedClaimGuest(2, "a@b.c", "again");
        var kept = await north.IsolatedKeepGuest(3, "a@b.c", "kept");
        await north.IsolatedPutGuest(4, "a@b.c", "renamed");
        await north.IsolatedPutGuestByBadge(5, "a@b.c", "by badge");

        var rows = await school.RowsAsOwnerAsync(Rows);

        await Assert.That(claimed).IsNotNull();
        await Assert.That(claimedAgain).IsNull();
        await Assert.That(kept).IsNull();
        await Assert.That(string.Join(", ", rows)).IsEqualTo("north 1 by badge, south 1 south");
    }

    [Test]
    public async Task A_tenant_that_names_another_one_changes_none_of_its_rows()
    {
        await using var school = await IsolatedSchool.CreateAsync();

        await using (var south = await school.OpenAsync(South))
        {
            await south.IsolatedPutGuest(1, "a@b.c", "south");
        }

        await using var north = await school.OpenAsync(North);

        await Assert
            .That(async () => await north.IsolatedPlantGuest(South, 9, "a@b.c", "planted"))
            .Throws<PostgresException>();

        var rows = await school.RowsAsOwnerAsync(Rows);

        await Assert.That(string.Join(", ", rows)).IsEqualTo("south 1 south");
    }

    // SQLite keeps nobody apart: the tenant is a member of the index all the same.
    [Test]
    public async Task SQLite_keeps_the_rows_of_two_tenants_apart_by_the_index()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");

        await using var south = await harness.Factory.OpenSessionAsync(
            IsolatedSchool.ValuesOf(South)
        );

        await south.IsolatedPutGuest(1, "a@b.c", "south");

        await using var north = await harness.Factory.OpenSessionAsync(
            IsolatedSchool.ValuesOf(North)
        );

        var claimed = await north.IsolatedClaimGuest(1, "a@b.c", "north");
        await north.IsolatedPutGuest(2, "a@b.c", "renamed");

        var rows = await harness.RowsAsync(
            "SELECT id || ' ' || name FROM \"isolation.guest\" ORDER BY tenant_id"
        );

        await Assert.That(claimed).IsNotNull();
        await Assert.That(string.Join(", ", rows)).IsEqualTo("1 renamed, 1 south");
    }
}
