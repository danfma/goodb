using System.Data.Common;
using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Depot;
using Goodb.Providers.ConformanceTests.Schema.Isolation;
using Goodb.Providers.ConformanceTests.Schema.Outbox;
using Goodb.Providers.ConformanceTests.Schema.Vacancy;
using Goodb.Providers.ConformanceTests.Schema.WholeKeys;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>An insert from a list (055) where it meets the features that came after it was written.</summary>
public sealed class ListInsertMeetingConformanceTests
{
    private static readonly Guid North = IsolatedSchool.North;

    private static readonly Guid South = IsolatedSchool.South;

    private static readonly Guid Code = new("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

    [Test]
    public async Task Each_row_of_a_list_takes_the_tenant_of_the_session_into_its_key()
    {
        await using var school = await IsolatedSchool.CreateAsync();
        await using var session = await school.OpenAsync(North);

        var keys = await session.TenantKeyAddOperations([
            new NewOperation(1, "one"),
            new NewOperation(2, "two"),
        ]);

        var rows = await school.RowsAsOwnerAsync("SELECT tenant_id::text FROM isolation.operation");

        await Assert.That(keys.Select(x => x.TenantId).Distinct().Single()).IsEqualTo(North);
        await Assert.That(keys.Count).IsEqualTo(2);
        await Assert.That(rows.Count).IsEqualTo(2);
        await Assert.That(rows.Distinct().Single()).IsEqualTo(North.ToString());
    }

    [Test]
    public async Task A_list_that_names_another_tenant_is_refused_and_writes_no_row()
    {
        await using var school = await IsolatedSchool.CreateAsync();

        await using (var session = await school.OpenAsync(North))
        {
            await Assert
                .That(async () =>
                    await session.TenantKeyAddOperationsOf([
                        new PlacedOperation(North, 1, "own"),
                        new PlacedOperation(South, 2, "planted"),
                    ])
                )
                .Throws<PostgresException>();
        }

        var rows = await school.RowsAsOwnerAsync("SELECT name FROM isolation.operation");

        await Assert.That(rows).IsEmpty();
    }

    // The shared part of the key of each item is held against the tenant that the insert takes (040).
    [Test]
    public async Task A_key_of_another_tenant_in_any_item_refuses_the_list_before_it_is_sent()
    {
        await using var school = await IsolatedSchool.CreateAsync();

        await using (var session = await school.OpenAsync(North))
        {
            await session.TenantKeyAddOperation(1, "own");

            await Assert
                .That(async () =>
                    await session.TenantKeyAddSteps([
                        new NewStep(10, new OperationKey(North, 1), "kept"),
                        new NewStep(11, new OperationKey(South, 1), "planted"),
                    ])
                )
                .Throws<SharedPartMismatchException>();
        }

        var rows = await school.RowsAsOwnerAsync("SELECT title FROM isolation.step");

        await Assert.That(rows).IsEmpty();
    }

    [Test]
    public async Task SQLite_takes_the_tenant_of_the_session_into_every_row()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        await using var session = await harness.Factory.OpenSessionAsync(
            IsolatedSchool.ValuesOf(North)
        );

        var keys = await session.TenantKeyAddOperations([
            new NewOperation(1, "one"),
            new NewOperation(2, "two"),
        ]);

        var written = await session.TenantKeyAddSteps([
            new NewStep(10, new OperationKey(North, 1), "first"),
            new NewStep(11, new OperationKey(North, 2), "second"),
        ]);

        await Assert.That(keys.Select(x => x.TenantId).Distinct().Single()).IsEqualTo(North);
        await Assert.That(written).IsEqualTo(2);
    }

    [Test]
    public async Task A_role_without_values_inserts_a_list_that_writes_its_tenants()
    {
        await using var database = await OutboxDatabase.CreateAsync();
        var dispatcher = database.Factory(await database.RoleAsync("outbox_dispatcher"));
        await using var session = await dispatcher.OpenSessionAsync();

        var written = await session.OutboxAddDeliveries([
            new NewDelivery(1, OutboxDatabase.North, "north"),
            new NewDelivery(2, OutboxDatabase.South, "south"),
        ]);

        var messages = await session.OutboxAddMessages([
            new NewDelivery(7, OutboxDatabase.South, "seven"),
        ]);

        var rows = await database.RowsAsOwnerAsync("SELECT id FROM outbox.delivery ORDER BY id");

        await Assert.That(written).IsEqualTo(2);
        await Assert.That(messages).IsEqualTo(1);
        await Assert.That(string.Join(",", rows)).IsEqualTo("1,2");
    }

    [Test]
    public async Task The_application_inserts_a_list_of_its_tenant_alone()
    {
        await using var database = await OutboxDatabase.CreateAsync();
        var app = database.Factory(await database.RoleAsync());

        await using (
            var session = await app.OpenSessionAsync(OutboxDatabase.ValuesOf(OutboxDatabase.North))
        )
        {
            await Assert
                .That(async () =>
                    await session.OutboxAddDeliveries([
                        new NewDelivery(1, OutboxDatabase.North, "own"),
                        new NewDelivery(2, OutboxDatabase.South, "planted"),
                    ])
                )
                .Throws<PostgresException>();
        }

        var rows = await database.RowsAsOwnerAsync("SELECT id FROM outbox.delivery");

        await Assert.That(rows).IsEmpty();
    }

    [Test]
    [Arguments("postgres", false)]
    [Arguments("postgres", true)]
    [Arguments("sqlite", false)]
    [Arguments("sqlite", true)]
    public async Task A_member_that_may_be_missing_is_missing_or_given_in_any_item(
        string provider,
        bool givenFirst
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddAccount(Code);
        await session.AddMembership(Code, Code);

        var given = new ListedTyped(
            1,
            "a@example.org",
            Code,
            "nick",
            new MembershipKey(Code, Code)
        );
        var missing = new ListedTyped(2, null, null, null, null);

        var written = await session.AddTypedList(givenFirst ? [given, missing] : [missing, given]);
        var rows = await session.Typed().ToListAsync();

        await Assert.That(written).IsEqualTo(2);
        await Assert.That(rows[0].Email).IsEqualTo("a@example.org");
        await Assert.That(rows[0].Legacy).IsEqualTo(Code);
        await Assert.That(rows[0].Nickname).IsEqualTo("nick");
        await Assert.That(rows[0].MembershipTenant).IsEqualTo(Code);
        await Assert.That(rows[1].Email).IsNull();
        await Assert.That(rows[1].Legacy).IsNull();
        await Assert.That(rows[1].Nickname).IsNull();
        await Assert.That(rows[1].MembershipTenant).IsNull();
        await Assert.That(rows.All(x => x.Address is null)).IsTrue();
    }

    // Every item without it: the column is filled from a list that holds only NULL.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_list_that_gives_a_member_in_no_item_writes_missing_values(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var written = await session.AddTypedList([
            new ListedTyped(1, null, null, null, null),
            new ListedTyped(2, null, null, null, null),
        ]);

        var rows = await session.Typed().ToListAsync();

        await Assert.That(written).IsEqualTo(2);
        await Assert.That(rows.All(x => x.Email is null && x.Legacy is null)).IsTrue();
    }

    // The unique is known by its columns, which the database already named (027).
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_upsert_from_a_list_updates_the_rows_of_a_unique_of_named_columns(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddDepositor(1, "ada");
        await session.StoreCrate(1, 1, "a", 5);

        var stocks = await session.StoreCrates([
            new CrateArrival(2, 1, "a", 7),
            new CrateArrival(3, 1, "b", 2),
        ]);

        await Assert.That(string.Join(",", stocks.Order())).IsEqualTo("2,7");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_key_twice_in_a_list_over_a_unique_is_refused(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddDepositor(1, "ada");

        var failure = await Assert
            .That(async () =>
                await session.StoreCrates([
                    new CrateArrival(1, 1, "a", 1),
                    new CrateArrival(2, 1, "a", 2),
                ])
            )
            .Throws<DuplicateKeyInListException>();

        await Assert.That(failure!.Entity).IsEqualTo("depot.Crate");
        await Assert.That(failure.Members.SequenceEqual(["owner", "code"])).IsTrue();
        await Assert.That(failure.InnerException).IsAssignableTo<DbException>();

        var stocks = await session.StoreCrates([new CrateArrival(3, 1, "a", 9)]);

        await Assert.That(stocks.Single()).IsEqualTo(9);
    }

    // SQLite answers this conflict over the rowid, whose column is one of the key (023).
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_conflict_over_the_primary_key_and_more_is_answered_item_by_item(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddBookings([new BookingArrival(1, 10, "old")]);

        await session.PutBookings([
            new BookingArrival(1, 10, "changed"),
            new BookingArrival(1, 11, "new"),
        ]);

        await session.KeepBookings([
            new BookingArrival(1, 11, "lost"),
            new BookingArrival(1, 12, "kept"),
        ]);

        var rows = await session.Bookings().ToListAsync();

        await Assert
            .That(string.Join(", ", rows.Select(x => $"{x.Id} {x.Note}")))
            .IsEqualTo("10 changed, 11 new, 12 kept");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_primary_key_of_another_row_of_the_key_refuses_the_list(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddBookings([new BookingArrival(1, 10, "mine")]);

        await Assert
            .That(async () =>
                await session.PutBookings([
                    new BookingArrival(1, 11, "first"),
                    new BookingArrival(2, 10, "theirs"),
                ])
            )
            .Throws<DbException>();

        var rows = await session.Bookings().ToListAsync();

        await Assert.That(rows.Single().Note).IsEqualTo("mine");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_key_twice_in_a_list_over_the_rowid_is_refused_by_an_update(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var failure = await Assert
            .That(async () =>
                await session.PutBookings([
                    new BookingArrival(1, 10, "one"),
                    new BookingArrival(1, 10, "two"),
                ])
            )
            .Throws<DuplicateKeyInListException>();

        await Assert.That(failure!.Entity).IsEqualTo("whole_keys.Booking");
        await Assert.That(failure.Members.SequenceEqual(["tenant_id", "id"])).IsTrue();
        await Assert.That(failure.InnerException).IsAssignableTo<DbException>();

        await Assert.That(await session.Bookings().ToListAsync()).IsEmpty();
    }

    // Within a unit, which is a savepoint of the transaction, the list is undone and the transaction goes on (051).
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_list_that_fails_in_a_unit_leaves_no_row_and_the_transaction_goes_on(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var caller = await Caller.ConnectAsync(harness, provider);
        await caller.BeginAsync();
        await caller.NoteAsync("before");

        await using (var session = caller.Session())
        {
            await using var unit = await session.JoinOrBeginTransactionAsync();

            await Assert
                .That(async () => await session.AddBookings(FailingInTheMiddle()))
                .Throws<DbException>();
        }

        await caller.NoteAsync("after");
        await caller.CommitAsync();

        await Assert.That((await Caller.NotesAsync(harness)).Count).IsEqualTo(2);
        await using var reader = await harness.Factory.OpenSessionAsync();

        await Assert.That(await reader.Bookings().ToListAsync()).IsEmpty();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_list_that_fails_alone_leaves_no_row_in_the_transaction_of_the_caller(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var caller = await Caller.ConnectAsync(harness, provider);
        await caller.BeginAsync();

        await using (var session = caller.Session())
        {
            await Assert
                .That(async () => await session.AddBookings(FailingInTheMiddle()))
                .Throws<DbException>();
        }

        // PostgreSQL aborts the transaction, and SQLite undoes the statement alone.
        if (provider == "postgres")
        {
            await caller.RollbackAsync();
        }
        else
        {
            await caller.CommitAsync();
        }

        await using var reader = await harness.Factory.OpenSessionAsync();

        await Assert.That(await reader.Bookings().ToListAsync()).IsEmpty();
    }

    private static IReadOnlyList<BookingArrival> FailingInTheMiddle() =>
        [new(1, 1, "written"), new(1, 1, "taken"), new(1, 3, "never")];
}
