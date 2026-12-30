using Goodb.Abstractions.Sessions;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.UserTypes.Domain;
using Goodb.UserTypes.Persistence.Absence;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// 052 with 045 and 054: a missing value of a type of the user, or of <c>Bytes</c>, is written and read on both
/// databases, and reaches no converter and no guard. A converter of a class throws if it is given none.
/// </summary>
public sealed class MissingUserTypeConformanceTests
{
    // A migration has the bases alone: the database holds no type of the user.
    private const string Held = """
        module app

        create module app
        create entity Sheet {
          id: Int @primary
          text: String?
          owner: Uuid?
          seen: DateTime?
          raw: Bytes?
        }
        """;

    private const string Emptied = """
        module app

        insert Sheet s { s.id = 1; s.text = "a"; s.owner = "11111111-1111-1111-1111-111111111111" }
        insert Sheet s { s.id = 2; s.text = null; s.owner = null; s.seen = null; s.raw = null }
        update Sheet s where s.id == 1 set { s.text = null; s.owner = null; s.seen = null; s.raw = null }
        """;

    private static readonly Email Ada = Email.From("ada@example.org");
    private static readonly Email Bob = Email.From("bob@example.org");
    private static readonly Handle Nickname = Handle.From("ada");

    private static readonly MemberId Member = MemberId.From(
        new Guid("11111111-1111-1111-1111-111111111111")
    );

    private static readonly TokenId Token = TokenId.From(
        new Guid("22222222-2222-2222-2222-222222222222")
    );

    private static readonly DateTime Instant = new(2026, 3, 1, 10, 30, 0, DateTimeKind.Utc);

    private static readonly Visit Seen = Visit.From(Instant);
    private static readonly Deadline Due = Deadline.From(Instant.AddDays(1));
    private static readonly byte[] Raw = [0, 1, 255];
    private static readonly Digest Hash = Digest.From([222, 173]);

    private static readonly SlotKey Morning = new(Member, Seen, 7);
    private static readonly SeatKey Front = new(Token, Due, Ada);

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_insert_writes_the_value_or_none(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await AssertFull(await AddFull(session, 1));
        await AssertEmpty(await AddMissing(session, 2));
        await AssertEmpty(await session.AddEmptySheet(3));

        var rows = await session.Sheets().ToListAsync();
        await AssertFull(rows[0]);
        await AssertEmpty(rows[1]);
        await AssertEmpty(rows[2]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_set_and_a_literal_null_take_the_value_away(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await AddFull(session, 1);

        await AssertEmpty((await SetMissing(session, 1))!);
        await AssertFull((await SetFull(session, 1))!);
        await AssertEmpty((await session.ClearSheet(1))!);
        await AssertEmpty((await session.Sheets().ToListAsync()).Single());
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_null_branch_is_written_beside_a_type_of_the_user(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await AddFull(session, 1);

        var kept = await session.PickSheet(1, true, Bob, Member, Seen, Hash);
        var taken = await session.PickSheet(1, false, Bob, Member, Seen, Hash);

        await Assert
            .That((kept!.Email, kept.Member, kept.Digest))
            .IsEqualTo(((Email?)Bob, (MemberId?)Member, (Digest?)Hash));
        await Assert.That(kept.Visit).IsNull();
        await Assert
            .That((taken!.Email, taken.Member, taken.Digest))
            .IsEqualTo(((Email?)null, (MemberId?)null, (Digest?)null));
        await Assert.That(taken.Visit).IsEqualTo(Seen);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_update_of_an_upsert_writes_the_value_or_none(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await AddFull(session, 1);

        await UpsertMissing(session, 1);
        await AssertEmpty(await Only(session));
        await session.UpsertSheet(1, Ada, Nickname, Member, Token, Seen, Due, Raw, Hash);
        await AssertFull(await Only(session));
        await session.UpsertEmptySheet(1);
        await AssertEmpty(await Only(session));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_fallback_stands_for_a_missing_value(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await AddFull(session, 1);
        await AddMissing(session, 2);

        await AssertFull((await FillMissing(session, 1))!);
        await AssertEmpty((await FillMissing(session, 2))!);

        var missing = await session
            .SheetsOr(null, null, null, null, null, null, null, null)
            .ToListAsync();

        var given = await session
            .SheetsOr(Bob, Nickname, Member, Token, Seen, Due, Raw, Hash)
            .ToListAsync();

        await Assert.That(missing[0].Email).IsEqualTo(Ada);
        await Assert.That(missing[1].Email).IsNull();
        await Assert.That(missing[1].Member).IsNull();
        await Assert.That(missing[1].Visit).IsNull();
        await Assert.That(missing[1].Deadline).IsNull();
        await Assert.That(missing[1].Raw).IsNull();
        await Assert.That(missing[1].Digest).IsNull();
        await Assert.That(given[0].Email).IsEqualTo(Ada);
        await Assert.That(given[1].Email).IsEqualTo(Bob);
        await Assert.That(given[1].Handle).IsEqualTo(Nickname);
        await Assert.That(given[1].Member).IsEqualTo(Member);
        await Assert.That(given[1].Token).IsEqualTo(Token);
        await Assert.That(given[1].Visit).IsEqualTo(Seen);
        await Assert.That(given[1].Deadline).IsEqualTo(Due);
        await Assert.That(given[1].Raw!.SequenceEqual(Raw)).IsTrue();
        await Assert.That(given[1].Digest).IsEqualTo(Hash);

        await AssertFull((await FillFull(session, 2))!);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_literal_or_another_parameter_stands_for_a_missing_value(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var other = Handle.From("other");

        var defaulted = await session.DefaultSheet(1, null, null, null, null, other);
        var given = await session.DefaultSheet(2, Ada, Member, Seen, Nickname, other);

        await Assert.That(defaulted.Email).IsEqualTo(Email.From("none@example.org"));

        await Assert
            .That(defaulted.Member)
            .IsEqualTo(MemberId.From(new Guid("33333333-3333-3333-3333-333333333333")));

        await Assert
            .That(defaulted.Visit)
            .IsEqualTo(Visit.From(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)));

        await Assert.That(defaulted.Handle).IsEqualTo(other);
        await Assert.That(given.Email).IsEqualTo(Ada);
        await Assert.That(given.Member).IsEqualTo(Member);
        await Assert.That(given.Visit).IsEqualTo(Seen);
        await Assert.That(given.Handle).IsEqualTo(Nickname);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_fallback_lets_a_missing_value_be_compared(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await AddFull(session, 1);

        var all = await session.SheetsOf(null, null, null).ToListAsync();
        var found = await session.SheetsOf(Ada, Seen, Raw).ToListAsync();
        var none = await session.SheetsOf(Bob, null, null).ToListAsync();

        await Assert.That(all.Count).IsEqualTo(1);
        await Assert.That(found.Count).IsEqualTo(1);
        await Assert.That(none.Count).IsEqualTo(0);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_reference_to_a_key_of_a_type_of_the_user_may_be_missing(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddPerson(Token);

        await Assert.That((await session.AddVisitor(1, null)).PersonId).IsNull();
        await Assert.That((await session.SetVisitor(1, Token))!.PersonId).IsEqualTo(Token);
        await Assert.That((await session.SetVisitor(1, null))!.PersonId).IsNull();
        await session.UpsertVisitor(1, Token);
        await session.UpsertVisitor(1, null);
        await Assert.That((await session.SetVisitor(1, null))!.PersonId).IsNull();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_missing_composite_key_is_neither_converted_nor_compared(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedReferred(session);

        await AssertUnbooked(
            await session.AddBooking(1, Member, Seen, Token, Due, null, null, null, null)
        );

        await AssertBooked((await session.SetBooking(1, Morning, Front, Morning, Front))!);
        await AssertUnbooked((await session.SetBooking(1, null, null, null, null))!);
        await session.SetBooking(1, Morning, Front, Morning, Front);
        await AssertUnbooked((await session.ClearBooking(1))!);

        await session.UpsertBooking(1, Member, Seen, Token, Due, Morning, Front);
        var upserted = (await session.Bookings().ToListAsync()).Single();
        await Assert.That(upserted.SlotNumber).IsEqualTo(7);
        await Assert.That(upserted.SeatCode).IsEqualTo(Ada);

        await session.UpsertBooking(1, Member, Seen, Token, Due, null, null);
        await AssertUnbooked((await session.Bookings().ToListAsync()).Single());

        await AssertBooked(
            await session.AddBooking(2, Member, Seen, Token, Due, Morning, Front, Morning, Front)
        );
    }

    // A part that is there is compared as before, and checked before anything is written.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_key_that_is_there_is_still_compared_and_checked(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedReferred(session);
        await session.AddBooking(1, Member, Seen, Token, Due, null, null, null, null);

        var unspecified = DateTime.SpecifyKind(Instant, DateTimeKind.Unspecified);
        var elsewhere = new SlotKey(Member, Visit.From(Instant.AddHours(1)), 7);
        var another = new SeatKey(Token, Deadline.From(Instant), Ada);

        await Assert
            .That(async () => await session.SetBooking(1, elsewhere, null, null, null))
            .Throws<SharedPartMismatchException>();

        await Assert
            .That(async () => await session.SetBooking(1, null, another, null, null))
            .Throws<SharedPartMismatchException>();

        await Assert
            .That(async () =>
                await session.SetBooking(
                    1,
                    null,
                    null,
                    new SlotKey(Member, Visit.From(unspecified), 7),
                    null
                )
            )
            .Throws<ArgumentException>();

        await Assert
            .That(async () =>
                await session.SetBooking(
                    1,
                    null,
                    null,
                    null,
                    new SeatKey(Token, Deadline.From(unspecified), Ada)
                )
            )
            .Throws<ArgumentException>();
    }

    // The transaction of the caller goes on, so a statement that ran before the date was refused would be kept.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_keys_of_two_statements_are_checked_only_where_they_are_there(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedReferred(session);
        await session.AddBooking(1, Member, Seen, Token, Due, null, null, null, null);
        await session.AddBooking(2, Member, Seen, Token, Due, null, null, null, null);

        await session.MoveBooking(1, 2, null, null);
        await session.MoveBooking(1, 2, null, Front);
        await using var transaction = await session.BeginTransactionAsync();
        var unspecified = DateTime.SpecifyKind(Instant, DateTimeKind.Unspecified);
        var refused = new SeatKey(Token, Deadline.From(unspecified), Ada);

        await Assert
            .That(async () => await session.MoveBooking(1, 2, Morning, refused))
            .Throws<ArgumentException>();

        var rows = await session.Bookings().ToListAsync();

        await Assert.That(rows[0].SpareNumber).IsNull();
        await Assert.That(rows[1].SpareSeatCode).IsEqualTo(Ada);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_date_that_is_there_is_checked_and_a_missing_one_is_not(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var unspecified = Visit.From(DateTime.SpecifyKind(Instant, DateTimeKind.Unspecified));

        await AssertEmpty(await AddMissing(session, 1));

        await Assert
            .That(async () =>
                await session.SetSheet(1, null, null, null, null, unspecified, null, null, null)
            )
            .Throws<ArgumentException>();
    }

    [Test]
    public async Task A_data_statement_of_a_migration_writes_null()
    {
        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();

        var report = await new MigrationApplier(
            postgres.DataSource,
            AppliedDatabase.ToolVersion
        ).ApplyAsync(LanguageMigrations.Directory(Held, Emptied));

        await sqlite.AppliesAsync(Held, Emptied);

        const string nulls = "SELECT text IS NULL, owner IS NULL, seen IS NULL, raw IS NULL FROM";

        await Assert.That(report.Refusal?.Message).IsNull();

        await Assert
            .That(await postgres.RowsAsync($"{nulls} app.sheet"))
            .IsEquivalentTo(["True|True|True|True", "True|True|True|True"]);

        await Assert
            .That(await sqlite.RowsAsync($"{nulls} \"app.sheet\""))
            .IsEquivalentTo(["1|1|1|1", "1|1|1|1"]);
    }

    private static async Task SeedReferred(ISession session)
    {
        await session.AddSlot(Member, Seen, 7);
        await session.AddSeat(Token, Due, Ada);
    }

    private static async Task<Sheet> Only(ISession session) =>
        (await session.Sheets().ToListAsync()).Single();

    private static ValueTask<Sheet> AddFull(ISession session, int id) =>
        session.AddSheet(id, Ada, Nickname, Member, Token, Seen, Due, Raw, Hash);

    private static ValueTask<Sheet> AddMissing(ISession session, int id) =>
        session.AddSheet(id, null, null, null, null, null, null, null, null);

    private static ValueTask<Sheet?> SetFull(ISession session, int id) =>
        session.SetSheet(id, Ada, Nickname, Member, Token, Seen, Due, Raw, Hash);

    private static ValueTask<Sheet?> SetMissing(ISession session, int id) =>
        session.SetSheet(id, null, null, null, null, null, null, null, null);

    private static ValueTask<Sheet?> FillFull(ISession session, int id) =>
        session.FillSheet(id, Ada, Nickname, Member, Token, Seen, Due, Raw, Hash);

    private static ValueTask<Sheet?> FillMissing(ISession session, int id) =>
        session.FillSheet(id, null, null, null, null, null, null, null, null);

    private static ValueTask<Sheet> UpsertMissing(ISession session, int id) =>
        session.UpsertSheet(id, null, null, null, null, null, null, null, null);

    private static async Task AssertFull(Sheet row)
    {
        await Assert.That(row.Email).IsEqualTo(Ada);
        await Assert.That(row.Handle).IsEqualTo(Nickname);
        await Assert.That(row.Member).IsEqualTo(Member);
        await Assert.That(row.Token).IsEqualTo(Token);
        await Assert.That(row.Visit).IsEqualTo(Seen);
        await Assert.That(row.Deadline).IsEqualTo(Due);
        await Assert.That(row.Raw!.SequenceEqual(Raw)).IsTrue();
        await Assert.That(row.Digest).IsEqualTo(Hash);
    }

    private static async Task AssertEmpty(Sheet row)
    {
        object?[] held =
        [
            row.Email,
            row.Handle,
            row.Member,
            row.Token,
            row.Visit,
            row.Deadline,
            row.Raw,
            row.Digest,
        ];

        await Assert.That(held.Count(x => x is not null)).IsEqualTo(0);
    }

    private static async Task AssertBooked(Booking row)
    {
        await Assert.That(row.SlotNumber).IsEqualTo(7);
        await Assert.That(row.SeatCode).IsEqualTo(Ada);
        await Assert.That(row.SpareOwner).IsEqualTo(Member);
        await Assert.That(row.SpareAt).IsEqualTo(Seen);
        await Assert.That(row.SpareSeatHolder).IsEqualTo(Token);
        await Assert.That(row.SpareSeatDue).IsEqualTo(Due);
        await Assert.That(row.SpareSeatCode).IsEqualTo(Ada);
    }

    private static async Task AssertUnbooked(Booking row)
    {
        object?[] held =
        [
            row.SlotNumber,
            row.SeatCode,
            row.SpareOwner,
            row.SpareAt,
            row.SpareNumber,
            row.SpareSeatHolder,
            row.SpareSeatDue,
            row.SpareSeatCode,
        ];

        await Assert.That(held.Count(x => x is not null)).IsEqualTo(0);
    }
}
