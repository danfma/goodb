using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Deliveries;
using Goodb.Providers.ConformanceTests.Schema.Isolation;
using Goodb.UserTypes.Domain;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// <c>returning</c> gives of a reference what the row holds of it (#418), the same that a <c>select</c> of it reads.
/// </summary>
public sealed class ReturnedReferenceConformanceTests
{
    private static readonly DepotKey First = new(1);

    private static readonly DepotKey Second = new(2);

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_insert_gives_the_keys_that_a_query_reads(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        var full = await session.AddDelivery(12, 7, First, Second, "two", 3, 4, 5, 6);
        var bare = await session.AddDelivery(13, 7, Second, null, "one", 5, 6, null, null);
        var read = (await session.DeliveryKeys()).ToDictionary(x => x.Id);

        await Assert.That(full.Depot).IsEqualTo(First);
        await Assert.That(full.Fallback).IsEqualTo(Second);
        await Assert.That(full.Named).IsEqualTo(new DepotByCode("two"));
        await Assert.That(full.Bay).IsEqualTo(new BayKey(7, 3, 4));
        await Assert.That(full.Spare).IsEqualTo(new BayKey(7, 5, 6));
        await Assert.That(bare.Fallback).IsNull();
        await Assert.That(bare.Spare).IsNull();

        foreach (var row in new[] { full, bare })
        {
            var selected = read[row.Id];

            await Assert
                .That((selected.Depot, selected.Fallback, selected.Named))
                .IsEqualTo((row.Depot, row.Fallback, row.Named));

            await Assert.That((selected.Bay, selected.Spare)).IsEqualTo((row.Bay, row.Spare));
        }
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_insert_from_a_list_gives_them_in_its_order(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        var added = await session.AddDeliveries([
            new NewDelivery(22, 7, First, null, "one", 5, 6),
            new NewDelivery(21, 7, First, Second, "one", 3, 4),
        ]);

        await Assert
            .That(added)
            .IsEquivalentTo(
                [
                    new AddDeliveriesResult(null, 22, new BayKey(7, 5, 6)),
                    new AddDeliveriesResult(Second, 21, new BayKey(7, 3, 4)),
                ],
                TUnit.Assertions.Enums.CollectionOrdering.Matching
            );
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_update_gives_the_parts_that_a_query_reads(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        var parts = (await session.WeighAll(5)).OrderBy(x => x.Seat).ToList();
        var read = await session.DeliveryParts();

        await Assert.That(parts[0]).IsEqualTo(new WeighAllResult(2, "two", 7, 5, 4));
        await Assert.That(parts[1]).IsEqualTo(new WeighAllResult(null, "one", null, null, 6));

        await Assert
            .That(read.Select(x => (x.Id, x.Code, x.TenantId, x.Row, x.Seat)))
            .IsEquivalentTo(parts.Select(x => (x.Id, x.Code, x.TenantId, x.Row, x.Seat)));

        await Assert.That(await session.WeighOne(10, 6)).IsEqualTo(1);
        await Assert.That(await session.WeighOne(99, 6)).IsNull();
        await Assert.That((await session.SpareOfOne(10, 6))!.TenantId).IsEqualTo(7);
        await Assert.That((await session.SpareOfOne(11, 6))!.TenantId).IsNull();
        await Assert.That(await session.SpareOfOne(99, 6)).IsNull();
        await Assert.That(await session.SendBack(10)).IsEqualTo(new SendBackResult(null, First));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_delete_gives_them_of_the_rows_that_it_dropped(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert
            .That(await session.DropDeliveries(1))
            .IsEquivalentTo([new BayKey(7, 5, 6), (BayKey?)null]);

        await session.AddDelivery(10, 7, First, Second, "two", 3, 4, 5, 6);
        await session.AddDelivery(11, 7, Second, null, "one", 5, 6, null, null);

        await Assert.That(await session.DropOne(99)).IsNull();
        await Assert.That(await session.DropOne(10)).IsEqualTo(new BayKey(7, 3, 4));
        await Assert.That(await session.DropSpareTenants(1)).IsEquivalentTo([(int?)null]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_upsert_gives_them_of_the_row_that_is_stored(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        var changed = await session.SaveDelivery(10, 7, Second, "one", 5, 6);
        var inserted = await session.SaveDelivery(30, 7, Second, "one", 5, 6);
        var kept = await session.KeepDelivery(10, 7, First, "one", 5, 6);
        var added = await session.KeepDelivery(31, 7, First, "one", 5, 6);

        await Assert
            .That(changed)
            .IsEqualTo(
                new SaveDeliveryResult(Second, new BayKey(7, 3, 4), new BayKey(7, 5, 6), Second)
            );

        await Assert
            .That(inserted)
            .IsEqualTo(new SaveDeliveryResult(Second, new BayKey(7, 5, 6), null, null));

        await Assert
            .That(kept)
            .IsEqualTo(new KeepDeliveryResult(Second, new BayKey(7, 5, 6), "two"));

        await Assert.That(added).IsEqualTo(new KeepDeliveryResult(First, null, "one"));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_update_of_chosen_rows_gives_them(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert
            .That((await session.TakeDeliveries(1)).Single())
            .IsEqualTo(new TakeDeliveriesResult(new BayKey(7, 3, 4), new BayKey(7, 5, 6), First));

        await Assert
            .That((await session.TakeDeliveries(5)).Single())
            .IsEqualTo(new TakeDeliveriesResult(new BayKey(7, 5, 6), null, Second));
    }

    [Test]
    public async Task An_update_that_skips_locked_rows_gives_them_of_the_others()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var holder = await SeededAsync(harness);
        await using var transaction = await holder.BeginTransactionAsync();
        await holder.WeighOne(10, 1);

        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert
            .That((await session.TakeFreeDeliveries(5)).Single())
            .IsEqualTo(new TakeFreeDeliveriesResult(new BayKey(7, 5, 6), null, Second));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_binding_holds_the_key_or_the_part_that_it_is_given(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert
            .That(await session.CopyReferences(10, 11))
            .IsEqualTo(new CopyReferencesResult(Second, First, new BayKey(7, 5, 6)));

        await session.SendBack(11);
        await session.AddDelivery(12, 7, Second, null, "one", 3, 4, null, null);

        // What was missing in the one is missing in the other, where there was a value.
        await Assert
            .That(await session.CopyReferences(12, 10))
            .IsEqualTo(new CopyReferencesResult(null, Second, null));
    }

    // One reference in the list has the whole of it read as a 'select' reads it, whatever the other members hold.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task What_stands_beside_a_reference_keeps_its_value(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        var signer = Email.From("ann@example.org");
        var at = new DateTime(2026, 3, 4, 5, 6, 7, 890, DateTimeKind.Unspecified);
        var marks = new HashSet<string> { "dry", "cold, \"wet\"" };

        var full = await session.AddVoucher(1, First, Second, marks, signer, at, "left");
        var bare = await session.AddVoucher(
            2,
            Second,
            null,
            new HashSet<string>(),
            signer,
            at,
            null
        );

        await Assert.That(full.Marks).IsEquivalentTo(marks);
        await Assert.That(bare.Marks).IsEmpty();

        await Assert
            .That((full.ReturnedTo, full.Signer, full.SignedAt, full.Note, full.Id))
            .IsEqualTo((Second, signer, at, "left", 1));

        await Assert
            .That((bare.ReturnedTo, bare.Signer, bare.SignedAt, bare.Note, bare.Id))
            .IsEqualTo((null, signer, at, null, 2));

        var read = await session.Vouchers();

        foreach (var (selected, returned) in read.Zip([full, bare]))
        {
            await Assert.That(selected.Marks).IsEquivalentTo(returned.Marks);

            await Assert
                .That((selected.ReturnedTo, selected.Signer, selected.SignedAt, selected.Note))
                .IsEqualTo(
                    (returned.ReturnedTo, returned.Signer, returned.SignedAt, returned.Note)
                );
        }

        var cleared = (await session.NoteVoucher(1, null))!;

        await Assert.That(cleared.Marks).IsEquivalentTo(marks);

        await Assert
            .That((cleared.Note, cleared.SignedAt, cleared.Signer, cleared.ReturnedTo))
            .IsEqualTo((null, at, signer, Second));

        var dropped = (await session.DropVouchers()).OrderBy(x => x.Depot.Id).ToList();

        await Assert.That(dropped[0].Marks).IsEquivalentTo(marks);
        await Assert.That(dropped[1].Marks).IsEmpty();

        await Assert
            .That(dropped.Select(x => (x.Depot, x.Signer, x.SignedAt, x.Note)))
            .IsEquivalentTo([(First, signer, at, (string?)null), (Second, signer, at, null)]);
    }

    // The key that is missing meets no row, and so no row has a tenant that the other key is not of.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_binding_without_a_key_meets_no_row(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert.That(await session.MoveSpares(11, new BayKey(7, 3, 4))).IsEqualTo(0);
        await Assert.That(await session.MoveSpares(10, new BayKey(7, 3, 4))).IsEqualTo(1);

        await Assert
            .That(async () => await session.MoveSpares(10, new BayKey(8, 3, 4)))
            .Throws<SharedPartMismatchException>();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_write_of_a_collection_with_a_table_gives_them(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        await Assert
            .That(await session.LabelDelivery(10, "fragile"))
            .IsEqualTo(new LabelDeliveryResult(new BayKey(7, 5, 6), Second, "two"));

        await Assert
            .That(await session.LabelDelivery(11, "fragile"))
            .IsEqualTo(new LabelDeliveryResult(null, null, "one"));

        await Assert.That(await session.LabelDelivery(99, "fragile")).IsNull();

        await Assert
            .That(await session.LabelWeighed(10, "heavy", 3))
            .IsEqualTo(new LabelWeighedResult(10, 12, new BayKey(7, 5, 6)));

        await Assert
            .That(await session.LabelComputed(10, "dry", 5))
            .IsEqualTo(new LabelComputedResult(10, 20, new BayKey(7, 5, 6)));

        await Assert
            .That(await session.AddLabelled(50, Second, new HashSet<string> { "a", "b" }, 5))
            .IsEqualTo(new AddLabelledResult(50, 10, 2));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_list_that_keeps_what_is_there_gives_them_of_every_row(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness);

        var rows = await session.KeepDeliveries([
            new NewDelivery(10, 7, Second, null, "one", 5, 6),
            new NewDelivery(11, 7, First, First, "two", 3, 4),
            new NewDelivery(40, 7, First, First, "two", 3, 4),
        ]);

        await Assert
            .That(rows)
            .IsEquivalentTo([
                new KeepDeliveriesResult(new BayKey(7, 5, 6), Second, new BayKey(7, 3, 4), 10),
                new KeepDeliveriesResult(null, null, new BayKey(7, 5, 6), 11),
                new KeepDeliveriesResult(null, First, new BayKey(7, 3, 4), 40),
            ]);
    }

    [Test]
    public async Task Under_a_policy_it_gives_those_of_the_tenant_alone()
    {
        await using var school = await IsolatedSchool.CreateAsync();

        foreach (var (tenant, id) in new[] { (IsolatedSchool.North, 1), (IsolatedSchool.South, 2) })
        {
            await using var session = await school.OpenAsync(tenant);

            await session.ReachAddCrate(
                tenant,
                3,
                4,
                "crate",
                1,
                new HashSet<string>(),
                new Dictionary<string, decimal>()
            );

            await session.ReachAddParcel(id, 3, new CrateKey(tenant, 3, 4), "new");
        }

        await using var north = await school.OpenAsync(IsolatedSchool.North);

        await Assert
            .That((await north.ReachNoteParcels("seen")).Single())
            .IsEqualTo(new ReachNoteParcelsResult(1, new CrateKey(IsolatedSchool.North, 3, 4)));

        await Assert.That(await north.ReachDropParcels()).IsEquivalentTo([IsolatedSchool.North]);

        await Assert
            .That(await school.RowsAsOwnerAsync("SELECT id::text FROM isolation.parcel"))
            .IsEquivalentTo(["2"]);
    }

    private static async Task<ISession> SeededAsync(ProviderHarness harness)
    {
        var session = await harness.Factory.OpenSessionAsync();
        await session.AddDepot(1, "first", "one");
        await session.AddDepot(2, "second", "two");

        foreach (var (row, seat) in new[] { (3, 4), (5, 6) })
        {
            await session.AddBay(7, row, seat);
        }

        await session.AddDelivery(10, 7, First, Second, "two", 3, 4, 5, 6);
        await session.AddDelivery(11, 7, Second, null, "one", 5, 6, null, null);

        return session;
    }
}
