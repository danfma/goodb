using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Providers.ConformanceTests.Schema.ColumnTypes;
using Goodb.Providers.ConformanceTests.Schema.Isolation;
using Goodb.Providers.ConformanceTests.Schema.Items;
using Goodb.Providers.ConformanceTests.Schema.Queue;
using Goodb.UserTypes.Domain;
using Goodb.UserTypes.Persistence;
using Goodb.UserTypes.Persistence.Helpdesk;
using Npgsql;
using static Goodb.Providers.ConformanceTests.RowLockConformanceTests;

namespace Goodb.Providers.ConformanceTests;

// Feature 059 beside the features that write to the same statement: 041, 044, 045, 047 and 050.
public sealed class RowLockFeatureConformanceTests
{
    private static readonly Guid Account = Guid.Parse("0a000000-0000-4000-8000-00000000000a");

    private static readonly Guid Note = Guid.Parse("0e000000-0000-4000-8000-00000000000e");

    // 044: the key of a column of another type is cast, and the two rows that 'of' names are locked.
    [Test]
    public async Task Rows_found_by_columns_of_another_type_are_locked()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddAccount(
            Account,
            "Ada@example.org",
            "10.0.0.1",
            "calm",
            Account,
            Account,
            "ada"
        );

        await session.AddNote(Note, Account, "first");
        await using var transaction = await session.BeginTransactionAsync();

        var row = (await session.AccountOfNoteLocked("ada@EXAMPLE.org").ToListAsync()).Single();

        await Assert.That(row.Account).IsEqualTo(Account);
        await Assert.That(row.Note).IsEqualTo(Note);

        await Assert
            .That(await RefusalAsync(harness, x => x.AccountLockedById(Account)))
            .IsEqualTo(LockNotAvailable);

        await Assert
            .That(await RefusalAsync(harness, x => x.NoteLockedById(Note)))
            .IsEqualTo(LockNotAvailable);
    }

    // 047: the item of a map and the values of an entity are read beside the row and stay free.
    [Test]
    public async Task The_item_of_a_map_is_read_beside_the_locked_row_and_is_not_locked()
    {
        await using var harness = await WaresAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();
        await using var transaction = await session.BeginTransactionAsync();

        var row = (await session.WareLocked(1, "fr").ToListAsync()).Single();

        await Assert.That(row.Label).IsEqualTo("oui");
        await Assert.That(row.Title!.Text).IsEqualTo("Chaise");
        await Assert.That(row.Names["fr"]).IsEqualTo("Chaise");
        await Assert.That(row.Texts).IsEquivalentTo(["Chaise"]);

        await Assert
            .That(await RefusalAsync(harness, x => x.WareOnlyLocked(1)))
            .IsEqualTo(LockNotAvailable);

        await Assert.That(await RefusalAsync(harness, x => x.WareTitleLocked(11))).IsNull();
    }

    // 047: an order by the item of a map, and a reference that is not there, in the block that locks the page.
    [Test]
    public async Task A_page_ordered_by_the_item_of_a_map_locks_its_rows_alone()
    {
        await using var harness = await WaresAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();
        await using var transaction = await session.BeginTransactionAsync();

        var page = await session.WarePageLocked("fr", 1).ToListAsync();

        await Assert.That(page.Single().Id).IsEqualTo(1);
        await Assert.That(page.Single().Heading!.Text).IsEqualTo("Chaise");
        await Assert.That(page.Single().Maker!.Emails).IsEquivalentTo(["a@x"]);

        await Assert
            .That(await RefusalAsync(harness, x => x.WareOnlyLocked(1)))
            .IsEqualTo(LockNotAvailable);

        await Assert.That(await RefusalAsync(harness, x => x.WareOnlyLocked(2))).IsNull();
        await Assert.That(await RefusalAsync(harness, x => x.WareTitleLocked(11))).IsNull();

        await using var second = await harness.Factory.OpenSessionAsync();
        await using var other = await second.BeginTransactionAsync();
        var next = (await second.WarePageLocked("fr", 1).ToListAsync()).Single();

        await Assert.That(next.Id).IsEqualTo(2);
        await Assert.That(next.Maker).IsNull();
        await Assert.That(next.Heading).IsNull();
    }

    [Test]
    public async Task SQLite_refuses_a_locked_item_of_a_map()
    {
        await using var harness = await WaresAsync("sqlite");
        await using var session = await harness.Factory.OpenSessionAsync();
        await using var transaction = await session.BeginTransactionAsync();

        await Assert.That(() => session.WareLocked(1, "fr")).Throws<NotSupportedException>();
        await Assert.That(() => session.WarePageLocked("fr", 1)).Throws<NotSupportedException>();
    }

    // 045: parameters and rows are converted as they are in a query without a lock.
    [Test]
    public async Task A_locked_query_takes_and_gives_the_types_of_the_user()
    {
        var owner = MemberId.From(Account);
        var code = new TicketCode("OPS");

        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddPlainMember(owner, Email.From("ada@example.org"));
        await session.AddTicket(code, TicketNumber.From(1), owner, TicketState.Open);
        await using var transaction = await session.BeginTransactionAsync();

        var member = (await session.MemberLocked(owner).ToListAsync()).Single();
        var ticket = (await session.TicketsLocked(code, 5).ToListAsync()).Single();

        await Assert.That(member.Email).IsEqualTo(Email.From("ada@example.org"));
        await Assert.That(ticket.Number).IsEqualTo(TicketNumber.From(1));
        await Assert.That(ticket.State).IsEqualTo(TicketState.Open);
        await Assert.That(ticket.Owner.Id).IsEqualTo(owner);

        await Assert
            .That(await RefusalAsync(harness, x => x.MemberLocked(owner)))
            .IsEqualTo(LockNotAvailable);
    }

    [Test]
    public async Task SQLite_refuses_a_locked_query_of_types_of_the_user()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        await using var session = await harness.Factory.OpenSessionAsync();
        await using var transaction = await session.BeginTransactionAsync();

        await Assert
            .That(() => session.MemberLocked(MemberId.From(Account)))
            .Throws<NotSupportedException>();
    }

    // 041 and 050: the values of the session go with the locked statement, which is logged, and its lock holds.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_session_with_values_locks_the_rows_of_its_tenant(bool logged)
    {
        var log = new RecordedLog();

        await using var school = await IsolatedSchool.CreateAsync(
            logged ? log.ForPostgreSql() : new PostgreSqlOptions()
        );

        await school.SeedAsync();
        log.Clear();
        await using var session = await school.OpenAsync(IsolatedSchool.North);

        await Assert.That(() => session.IsolatedPupilsTaken(5)).Throws<InvalidOperationException>();

        await Assert.That(log.Entries).IsEmpty();

        await using var transaction = await session.BeginTransactionAsync();
        var taken = await session.IsolatedPupilsTaken(5).ToListAsync();

        await Assert.That(taken.Select(x => x.Id)).IsEquivalentTo([1]);

        await using var owner = new NpgsqlConnection(school.OwnerConnection);
        await owner.OpenAsync();

        await using var command = new NpgsqlCommand(
            "SELECT id FROM isolation.pupil ORDER BY id FOR UPDATE SKIP LOCKED",
            owner
        );

        // The pupil of the north is held; that of the south is free.
        await Assert.That(await command.ExecuteScalarAsync()).IsEqualTo((object)101);

        if (logged)
        {
            await Assert
                .That(log.Entries.Count(x => x.Message.Contains("FOR UPDATE OF")))
                .IsEqualTo(1);
        }
    }

    // 037: the values that a column holds are counted beside the lock.
    [Test]
    public async Task A_row_is_locked_by_a_query_that_counts_the_values_of_a_column()
    {
        await using var harness = await WaresAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();
        await using var transaction = await session.BeginTransactionAsync();

        var row = (await session.WaresLabelledLocked(1).ToListAsync()).Single();

        await Assert.That((row.Id, row.Labels)).IsEqualTo((1, 1));

        await Assert
            .That(await RefusalAsync(harness, x => x.WareOnlyLocked(1)))
            .IsEqualTo(LockNotAvailable);

        await Assert.That(await RefusalAsync(harness, x => x.WareOnlyLocked(2))).IsNull();
    }

    private static async Task<ProviderHarness> WaresAsync(string provider)
    {
        var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddMaker(1);
        await session.AddContact(1, 1, "a@x");

        foreach (var id in new[] { 1, 2 })
        {
            await session.AddWare(
                id,
                "fr",
                new DateOnly(2026, 3, 4),
                Account,
                new Dictionary<string, string> { ["fr"] = "oui" },
                new Dictionary<int, decimal>(),
                new Dictionary<Guid, bool>(),
                new Dictionary<DateOnly, DateTime>()
            );
        }

        await session.GiveMaker(1, 1);
        await session.AddWareTitle(11, 1, "fr", "Chaise");

        return harness;
    }
}
