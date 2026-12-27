using System.Data.Common;
using Goodb.Abstractions.Sessions;
using Goodb.UserTypes.Domain;
using Goodb.UserTypes.Persistence;
using Goodb.UserTypes.Persistence.Helpdesk;
using Microsoft.Data.Sqlite;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// 045: the members of the helpdesk have the types of a domain that has no Goodb, and the databases hold the values of
/// the bases.
/// </summary>
public sealed class UserTypeConformanceTests
{
    private static readonly MemberId Ada = MemberId.From(
        new Guid("11111111-1111-1111-1111-111111111111")
    );

    private static readonly MemberId Bob = MemberId.From(
        new Guid("22222222-2222-2222-2222-222222222222")
    );

    private static readonly Email AdaMail = Email.From("ada@example.org");
    private static readonly Email BobMail = Email.From("bob@example.org");

    private static readonly Visit Seen = Visit.From(
        new DateTime(2026, 3, 1, 10, 30, 0, DateTimeKind.Utc)
    );

    private static readonly TicketCode Ops = new("OPS");

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Entities_are_written_and_read_with_the_types_of_the_user(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var ada = (await session.MemberById(Ada).ToListAsync()).Single();
        var bob = (await session.MemberByEmail(BobMail).ToListAsync()).Single();

        await Assert.That(ada.Email).IsEqualTo(AdaMail);
        await Assert.That(ada.Priority).IsNull();
        await Assert.That(ada.Seen).IsNull();
        await Assert.That(ada.BossId).IsNull();
        await Assert.That(bob.Id).IsEqualTo(Bob);
        await Assert.That(bob.Priority).IsEqualTo(Priority.From(5));
        await Assert.That(bob.Seen).IsEqualTo(Seen);
        await Assert.That(bob.BossId).IsEqualTo(Ada);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Parameters_lists_and_optional_ones_are_converted(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var listed = await session.MembersIn([AdaMail], [Priority.From(5)]).ToListAsync();
        var everyone = await session.Search(null, null, null).ToListAsync();
        var found = await session.Search(BobMail, Priority.From(5), Seen).ToListAsync();
        var missed = await session.Search(null, Priority.From(9), null).ToListAsync();

        await Assert.That(listed.Select(x => x.Email).SequenceEqual([AdaMail, BobMail])).IsTrue();
        await Assert.That(everyone.Select(x => x.Email).SequenceEqual([AdaMail, BobMail])).IsTrue();
        await Assert.That(found.Single().Email).IsEqualTo(BobMail);
        await Assert.That(missed).IsEmpty();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Compositions_shapes_and_into_records_have_them(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var roster = await session.Roster().ToListAsync();
        var shaped = await session.Shaped().ToListAsync();
        var cards = await session.Cards().ToListAsync();
        var greetings = await session.Greetings().ToListAsync();

        await Assert.That(roster[0].Priority).IsEqualTo(Priority.From(1));
        await Assert.That(roster[0].Boss).IsNull();
        await Assert.That(roster[0].Senior).IsEqualTo(AdaMail);
        await Assert.That(roster[1].Priority).IsEqualTo(Priority.From(5));
        await Assert.That(roster[1].Seen).IsEqualTo(Seen);
        await Assert.That(roster[1].Boss).IsEqualTo(Ada);
        await Assert.That(roster[1].Senior).IsEqualTo(AdaMail);

        await Assert.That(shaped[0].Boss).IsNull();
        await Assert.That(shaped[0].Tickets.Single().Code).IsEqualTo(Ops);
        await Assert.That(shaped[0].Tickets.Single().Number).IsEqualTo(TicketNumber.From(1));
        await Assert.That(shaped[0].Tickets.Single().State).IsEqualTo(TicketState.Open);
        await Assert.That(shaped[1].Boss!.Email).IsEqualTo(AdaMail);

        await Assert.That(cards[0]).IsEqualTo(new MemberCard(AdaMail, null, null));

        await Assert
            .That(cards[1])
            .IsEqualTo(new MemberCard(BobMail, Priority.From(5), new BossCard(AdaMail)));

        await Assert.That(greetings.Select(x => x.Mail).SequenceEqual([AdaMail, BobMail])).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Min_and_max_have_them_and_no_row_is_null(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var ranges = (await session.Ranges(Ada).ToListAsync()).Single();

        await Assert.That(ranges.Highest).IsEqualTo(Priority.From(5));
        await Assert.That(ranges.Lowest).IsEqualTo(Priority.From(5));
        await Assert.That(ranges.First).IsEqualTo(TicketNumber.From(1));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_enum_is_stored_as_its_words_and_composite_keys_hold_types_of_the_user(
        string provider
    )
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var ticket = (await session.TicketsInState(TicketState.Closed).ToListAsync()).Single();

        var both = await session
            .TicketsInStates([TicketState.Open, TicketState.Closed])
            .ToListAsync();

        var key = new TicketKey(Ops, TicketNumber.From(1));
        await session.AddNote(1, key);
        var note = (await session.NotesOf(key).ToListAsync()).Single();

        await Assert.That(ticket.Number).IsEqualTo(TicketNumber.From(2));
        await Assert.That(both.Count).IsEqualTo(2);
        await Assert.That(both[0].State).IsEqualTo(TicketState.Open);
        await Assert.That(both[0].OwnerId).IsEqualTo(Ada);
        await Assert.That(note.TicketCode).IsEqualTo(Ops);
        await Assert.That(note.TicketNumber).IsEqualTo(TicketNumber.From(1));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_returned_value_and_a_with_binding_are_converted(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var carol = MemberId.From(Guid.NewGuid());

        var opened = await session.OpenAccount(
            carol,
            Email.From("carol@example.org"),
            Ops,
            TicketNumber.From(7)
        );

        var renamed = await session.RenameMember(carol, Email.From("caroline@example.org"));

        await Assert.That(opened!.OwnerId).IsEqualTo(carol);
        await Assert.That(renamed).IsEqualTo(Email.From("caroline@example.org"));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_key_that_an_update_returns_goes_into_the_statement_after_it(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var carol = MemberId.From(Guid.NewGuid());
        await session.AddPlainMember(carol, Email.From("carol@example.org"));

        var moved = await session.ReportTo(Bob, Email.From("robert@example.org"), carol);

        await Assert.That(moved!.BossId).IsEqualTo(Bob);
    }

    // The transaction of the caller goes on, so a statement that ran before the null was found would be kept.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_null_in_a_list_is_refused_before_the_first_statement(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await using var transaction = await session.BeginTransactionAsync();
        var renamed = Email.From("robert@example.org");

        await Assert
            .That(async () =>
                await session.PromoteAll(Bob, renamed, [AdaMail, null!], Priority.From(1))
            )
            .Throws<ArgumentException>();

        var changed = await session.MemberByEmail(renamed).ToListAsync();

        await Assert.That(changed.Count).IsEqualTo(0);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_value_that_the_base_does_not_hold_is_of_the_wider_type(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var priorities = await session.WidePriorities().ToListAsync();

        await Assert
            .That(priorities.Select(x => x.Whole).SequenceEqual([3_000_000_000L, 5L]))
            .IsTrue();

        await Assert.That(priorities.Select(x => (double)x.Real).SequenceEqual([1.5, 5])).IsTrue();

        await Assert
            .That(priorities.Select(x => x.Either).SequenceEqual([3_000_000_000L, 5L]))
            .IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_optional_composite_key_filters_only_when_it_is_given(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var key = new TicketKey(Ops, TicketNumber.From(1));
        await session.AddNote(1, key);
        await session.AddNote(2, new TicketKey(Ops, TicketNumber.From(2)));

        var all = await session.MaybeNotes(null).ToListAsync();
        var some = await session.MaybeNotes(key).ToListAsync();

        await Assert.That(all.Count).IsEqualTo(2);
        await Assert.That(some.Single().Id).IsEqualTo(1);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task What_goes_into_a_collection_of_the_base_is_converted(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var first = Email.From("first@example.org");
        var second = Email.From("second@example.org");

        var set = await session.SetAliases(Ada, [first]);
        var added = await session.AddAliases(Ada, [second]);
        var dropped = await session.DropAlias(Ada, first);
        var passed = await session.PassOn(Bob, Ada, Email.From("robert@example.org"));

        await Assert.That(set!.SequenceEqual([first.Value])).IsTrue();
        await Assert.That(added!.SequenceEqual([first.Value, second.Value])).IsTrue();
        await Assert.That(dropped!.SequenceEqual([second.Value])).IsTrue();
        await Assert.That(passed!.SequenceEqual([second.Value, "robert@example.org"])).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task What_the_converter_refuses_reaches_the_caller(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddPlainMember(Ada, AdaMail);

        // SQLite has no schemas: the module is a part of the name of the table.
        var table = provider == "postgres" ? "helpdesk.member" : "\"helpdesk.member\"";
        await ExecuteAsync(harness, provider, $"update {table} set email = 'nobody'");

        await Assert
            .That(async () => await session.MemberById(Ada).ToListAsync())
            .Throws<FormatException>();

        await Assert
            .That(async () => await session.TicketsInState((TicketState)9).ToListAsync())
            .Throws<ArgumentOutOfRangeException>();
    }

    // The column is a varchar(36) on PostgreSQL, which compares with no uuid and is read as none without a cast.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_type_of_the_user_is_kept_in_a_column_of_another_type(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync(SeenBy(Ada));
        var (first, second) = await AddBadgesAsync(session);

        var listed = await session.BadgesIn([first.Id, second.Id]).ToListAsync();

        await Assert.That(listed.Select(x => x.Id).SequenceEqual([first.Id, second.Id])).IsTrue();
        await Assert.That(listed[0].ReplacesId).IsNull();
        await Assert.That(listed[1].ReplacesId).IsEqualTo(first.Id);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_session_value_of_the_scalar_has_the_type_of_the_user(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync(SeenBy(Ada));
        await using var other = await harness.Factory.OpenSessionAsync(SeenBy(Bob));
        var (first, second) = await AddBadgesAsync(session);

        var own = await session.BadgesOfTheViewer().ToListAsync();
        var others = await other.BadgesOfTheViewer().ToListAsync();

        await Assert.That(first.Author).IsEqualTo(Ada);
        await Assert.That(own.Select(x => x.Id).SequenceEqual([first.Id, second.Id])).IsTrue();
        await Assert.That(own[0].Viewer).IsEqualTo(Ada);
        await Assert.That(others).IsEmpty();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_item_of_a_map_has_them_and_one_that_is_not_there_is_null(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync(SeenBy(Ada));
        var (first, second) = await AddBadgesAsync(session);

        var open = await session.BadgeItems(TicketState.Open).ToListAsync();
        var closed = await session.BadgeItems(TicketState.Closed).ToListAsync();
        var openStaff = (await session.BadgeItemsOfStaff(TicketState.Open).ToListAsync()).Single();

        var closedStaff = (
            await session.BadgeItemsOfStaff(TicketState.Closed).ToListAsync()
        ).Single();

        await Assert.That(open[0].Badge!.Id).IsEqualTo(first.Id);
        await Assert.That(open[0].Badge!.MemberId).IsEqualTo(Ada);
        await Assert.That(open[0].Badge!.ReplacesId).IsNull();
        await Assert.That(open[0].Mail).IsEqualTo(AdaMail);
        await Assert.That(open[0].Shown!.Replaces).IsNull();
        await Assert.That(open[1].Badge).IsNull();
        await Assert.That(open[1].Mail).IsNull();
        await Assert.That(open[1].Shown).IsNull();
        await Assert.That(closed[1].Shown!.Replaces!.Id).IsEqualTo(first.Id);

        await Assert.That(openStaff.Staff.Single().Badge).IsNull();
        await Assert.That(closedStaff.Staff.Single().Badge!.Id).IsEqualTo(second.Id);
        await Assert.That(closedStaff.Staff.Single().Badge!.MemberId).IsEqualTo(Bob);
        await Assert.That(closedStaff.Staff.Single().Badge!.Mail).IsEqualTo(BobMail);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Values_that_an_entity_holds_are_of_the_base_they_are_declared_with(
        string provider
    )
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync(SeenBy(Ada));
        await AddBadgesAsync(session);

        var found = (await session.MailsOf(AdaMail).ToListAsync()).Single();

        await Assert.That(found.Mails.Single()).IsEqualTo(AdaMail.Value);
        await Assert.That(found.Badges[TicketState.Open].Mail).IsEqualTo(AdaMail);
    }

    private static HelpdeskSessionValues SeenBy(MemberId viewer) => new() { Viewer = viewer };

    private static async Task<(Badge First, Badge Second)> AddBadgesAsync(ISession session)
    {
        var id = MemberId.From(new Guid("33333333-3333-3333-3333-333333333333"));
        var next = MemberId.From(new Guid("44444444-4444-4444-4444-444444444444"));

        var first = await session.AddFirstBadge(id, Ada, TicketState.Open, AdaMail);
        var second = await session.AddBadge(next, Bob, TicketState.Closed, BobMail, id);

        return (first, second);
    }

    private static async Task ExecuteAsync(ProviderHarness harness, string provider, string sql)
    {
        await using DbConnection connection =
            provider == "postgres"
                ? new NpgsqlConnection(harness.ConnectionString)
                : new SqliteConnection(harness.ConnectionString);

        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<ProviderHarness> SeededAsync(string provider)
    {
        var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddPlainMember(Ada, AdaMail);
        await session.AddMember(Bob, BobMail, Priority.From(5), Seen, Ada);
        await session.AddTicket(Ops, TicketNumber.From(1), Ada, TicketState.Open);
        await session.AddTicket(Ops, TicketNumber.From(2), Bob, TicketState.Closed);

        return harness;
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Rows_of_a_list_go_through_the_converters(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var written = await session
            .AddMembers([
                new NewMember(Ada, AdaMail, null, null),
                new NewMember(Bob, BobMail, Priority.From(5), Seen),
            ])
            .ToListAsync();

        var bob = written.Single(x => x.Id == Bob);

        await Assert.That(written.Count).IsEqualTo(2);
        await Assert.That(bob.Email).IsEqualTo(BobMail);
        await Assert.That(bob.Priority).IsEqualTo(Priority.From(5));
        await Assert.That(bob.Seen).IsEqualTo(Seen);
        await Assert.That(written.Single(x => x.Id == Ada).Seen).IsNull();
    }
}
