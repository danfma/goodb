using Goodb.Abstractions.Sessions;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Providers.ConformanceTests.Schema.Missing;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Feature 052: a missing value is written, from a parameter that may be missing and from <c>null</c>.</summary>
public sealed class MissingValueConformanceTests
{
    private const string Noted = """
        module app;

        create module app;
        create entity Person { id: Int @primary; }
        create entity Task { id: Int @primary; note: String?; boss: Person?; }
        """;

    private const string Cleared = """
        module app;

        insert Person p { p.id = 1 }
        insert Task t { t.id = 1 t.note = "n" t.boss = 1 }
        update Task t where t.id == 1 set { t.note = null t.boss = null }
        """;

    private static readonly DateTime Instant = new(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc);
    private static readonly DateTime Wall = new(2026, 3, 4, 5, 6, 7, DateTimeKind.Unspecified);
    private static readonly Guid Token = new("0f8fad5b-d9cb-469f-a165-70867728950e");

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_insert_takes_every_parameter_missing(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await AddMissing(session, 1);

        await AssertNothingIsHeld(await Only(session));
        await Assert.That((await Only(session)).Status).IsNull();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_update_writes_every_value_and_then_takes_each_away(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedReferred(session);
        await AddMissing(session, 1);

        await Assert.That(await SetPresent(session, 1)).IsEqualTo(1);
        var full = await Only(session);

        await Assert.That(full.Text).IsEqualTo("t");
        await Assert.That(full.Letter).IsEqualTo('a');
        await Assert.That(full.Tiny).IsEqualTo((byte)2);
        await Assert.That(full.Small).IsEqualTo((short)3);
        await Assert.That(full.Whole).IsEqualTo(4);
        await Assert.That(full.Large).IsEqualTo(5L);
        await Assert.That(full.Single).IsEqualTo(1.5f);
        await Assert.That(full.Real).IsEqualTo(2.5d);
        await Assert.That(full.Price).IsEqualTo(9.5m);
        await Assert.That(full.Flag).IsTrue();
        await Assert.That(full.Token).IsEqualTo(Token);
        await Assert.That(full.Instant).IsEqualTo(Instant);
        await Assert.That(full.Wall).IsEqualTo(Wall);
        await Assert.That(full.Day).IsEqualTo(new DateOnly(2026, 3, 4));
        await Assert.That(full.Hour).IsEqualTo(new TimeOnly(5, 6, 7));
        await Assert.That(full.Document).IsNotNull();
        await Assert.That(full.Exact).IsEqualTo("[2]");
        await Assert.That(full.Code).IsEqualTo("c");
        await Assert.That(full.Rank).IsEqualTo(7);
        await Assert.That(full.Seen).IsEqualTo(Instant);
        await Assert.That(full.Status).IsEqualTo("set");
        await Assert.That(full.OwnerId).IsEqualTo(1);
        await Assert.That(full.SeatRow).IsEqualTo(1);
        await Assert.That(full.SeatColumn).IsEqualTo(2);
        await Assert.That(full.StudentId).IsEqualTo(1);

        await Assert.That(await SetMissing(session, 1)).IsEqualTo(1);
        await AssertNothingIsHeld(await Only(session));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Null_takes_each_value_away(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedReferred(session);
        await AddMissing(session, 1);
        await SetPresent(session, 1);

        await Assert.That(await session.ClearHolder(1)).IsEqualTo(1);

        await AssertNothingIsHeld(await Only(session));
        await Assert.That((await Only(session)).Status).IsNull();
    }

    // A missing value is written over a default, which only a member that is left out takes.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Null_is_written_and_not_the_default(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddEmpty(1, 1);
        await session.AddDefaulted(2, 1);

        var rows = await session.Holders().ToListAsync();
        await Assert.That(rows[0].Status).IsNull();
        await Assert.That(rows[1].Status).IsEqualTo("open");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_upsert_writes_the_missing_value_over_the_row(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedReferred(session);

        await session.PutHolder(1, 1, new DateOnly(2026, 1, 2), new SeatKey(1, 2), 1);
        await Assert.That((await Only(session)).SeatColumn).IsEqualTo(2);

        await session.PutHolder(1, 1, null, null, null);
        var row = await Only(session);

        await Assert.That(row.Day).IsNull();
        await Assert.That(row.SeatRow).IsNull();
        await Assert.That(row.SeatColumn).IsNull();
        await Assert.That(row.StudentId).IsNull();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_binding_and_returning_take_a_missing_value(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddThenHold(1, 1, null, null);
        await session.AddThenHold(2, 2, Instant, Wall);

        var rows = await session.Holders().ToListAsync();
        await Assert.That(rows[0].Instant).IsNull();
        await Assert.That(rows[0].Wall).IsNull();
        await Assert.That(rows[1].Instant).IsEqualTo(Instant);
        await Assert.That((await session.Reschedule(1, null))!.Day).IsNull();
        await Assert
            .That((await session.Reschedule(1, new DateOnly(2026, 1, 2)))!.Day)
            .IsEqualTo(new DateOnly(2026, 1, 2));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_parameter_that_may_be_missing_is_computed_with(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddDefaulted(1, 1);

        await session.Raise(1, null);
        var missing = await Only(session);
        await session.Raise(1, 4);
        var given = await Only(session);

        await Assert
            .That((missing.Whole, missing.Large, missing.Text))
            .IsEqualTo((1, null, "none"));
        await Assert.That((given.Whole, given.Large, given.Text)).IsEqualTo((5, 4L, "some"));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_query_selects_a_parameter_that_may_be_missing(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddDefaulted(1, 1);

        var missing = (await session.Echoes(null, null, null).ToListAsync()).Single();
        var given = (await session.Echoes("w", 3, Instant).ToListAsync()).Single();

        await Assert
            .That((missing.Word, missing.OrText, missing.Number, missing.Absent))
            .IsEqualTo(((string?)null, (string?)null, (int?)null, true));
        await Assert.That(missing.WhenSeen).IsNull();
        await Assert
            .That((given.Word, given.OrText, given.Number, given.Absent))
            .IsEqualTo(("w", "w", 3, false));
        await Assert.That(given.WhenSeen).IsEqualTo(Instant);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_key_of_several_columns_is_asked_whether_it_is_missing(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddDefaulted(1, 1);
        var seat = new SeatKey(1, 2);

        await Assert.That(await session.HeldWhenMissing(null).CountAsync()).IsEqualTo(1);
        await Assert.That(await session.HeldWhenMissing(seat).CountAsync()).IsEqualTo(0);
        await Assert.That(await session.HeldWhenGiven(null).CountAsync()).IsEqualTo(0);
        await Assert.That(await session.HeldWhenGiven(seat).CountAsync()).IsEqualTo(1);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_missing_key_is_not_compared_with_the_shared_parts(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddPupil(1, 1);
        await session.AddSlot(Instant, 1);

        await session.AddBooking(1, 2, Instant, null, null);
        await session.AddBooking(2, 1, Instant, new PupilKey(1, 1), new SlotKey(Instant, 1));
        await Assert.That(await session.MoveBooking(2, null, null)).IsEqualTo(1);
        await Assert
            .That(await session.MoveBooking(2, new PupilKey(1, 1), new SlotKey(Instant, 1)))
            .IsEqualTo(1);
        await Assert.That(await session.ClearBooking(2)).IsEqualTo(1);

        var rows = await session.Bookings().ToListAsync();
        await Assert.That(rows.Select(x => x.PupilId)).IsEquivalentTo([(int?)null, null]);
        await Assert.That(rows.Select(x => x.Tenant)).IsEquivalentTo([2, 1]);
        await Assert
            .That(async () => await session.AddBooking(3, 2, Instant, new PupilKey(1, 1), null))
            .Throws<SharedPartMismatchException>();
        await Assert
            .That(async () => await session.MoveBooking(1, new PupilKey(1, 1), null))
            .Throws<SharedPartMismatchException>();
    }

    [Test]
    public async Task A_data_statement_of_a_migration_writes_null()
    {
        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();

        var report = await new MigrationApplier(
            postgres.DataSource,
            AppliedDatabase.ToolVersion
        ).ApplyAsync(LanguageMigrations.Directory(Noted, Cleared));

        await sqlite.AppliesAsync(Noted, Cleared);

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert
            .That(await postgres.RowsAsync("SELECT note IS NULL, boss_id IS NULL FROM app.task"))
            .IsEquivalentTo(["True|True"]);
        await Assert
            .That(await sqlite.RowsAsync("SELECT note IS NULL, boss_id IS NULL FROM \"app.task\""))
            .IsEquivalentTo(["1|1"]);
    }

    private static async Task SeedReferred(ISession session)
    {
        await session.AddOwner(1);
        await session.AddSeat(1, 2);
        await session.AddStudent(1, 1);
    }

    private static async Task<Holder> Only(ISession session) =>
        (await session.Holders().ToListAsync()).Single();

    // PostgreSQL types a CASE whose branch is NULL by the parameter or the literal of the other one.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_branch_that_is_null_takes_the_type_of_the_column(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedReferred(session);
        await session.AddDefaulted(1, 1);

        var kept = await session.PickHolder(1, true, true, Token, Instant, Wall, 4, 9.5m, "[1]", 1);
        var taken = await session.PickHolder(
            1,
            false,
            false,
            Token,
            Instant,
            Wall,
            4,
            9.5m,
            "[1]",
            1
        );

        await Assert
            .That((kept!.Token, kept.Instant))
            .IsEqualTo(((Guid?)Token, (DateTime?)Instant));
        await Assert.That(kept.Wall).IsNull();
        await Assert.That((kept.Whole, kept.Price)).IsEqualTo(((int?)4, (decimal?)9.5m));
        await Assert.That(kept.Document).IsNotNull();
        await Assert.That(kept.Day).IsEqualTo(new DateOnly(2026, 1, 2));
        await Assert.That(kept.Hour).IsNull();
        await Assert.That(kept.OwnerId).IsEqualTo(1);
        await Assert.That((taken!.Token, taken.Instant)).IsEqualTo(((Guid?)null, (DateTime?)null));
        await Assert.That(taken.Wall).IsEqualTo(Wall);
        await Assert.That((taken.Whole, taken.Price)).IsEqualTo(((int?)null, (decimal?)null));
        await Assert.That(taken.Document).IsNull();
        await Assert.That(taken.Day).IsNull();
        await Assert.That(taken.Hour).IsEqualTo(new TimeOnly(5, 6, 7));
        await Assert.That(taken.OwnerId).IsNull();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_insert_and_an_upsert_take_a_null_branch(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var inserted = await session.PutPicked(1, true, Token, Instant);
        var updated = await session.PutPicked(1, false, Token, Instant);

        await Assert
            .That((inserted!.Token, inserted.Instant))
            .IsEqualTo(((Guid?)Token, (DateTime?)null));
        await Assert
            .That((updated!.Token, updated.Instant))
            .IsEqualTo(((Guid?)null, (DateTime?)Instant));
    }

    private static async Task AddMissing(ISession session, int id) =>
        await session.AddHolder(
            id,
            1,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null
        );

    private static ValueTask<int> SetMissing(ISession session, int id) =>
        session.SetHolder(
            id,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null
        );

    private static ValueTask<int> SetPresent(ISession session, int id) =>
        session.SetHolder(
            id,
            "t",
            'a',
            2,
            3,
            4,
            5,
            1.5f,
            2.5,
            9.5m,
            true,
            Token,
            Instant,
            Wall,
            new DateOnly(2026, 3, 4),
            new TimeOnly(5, 6, 7),
            "{\"a\":1}",
            "[2]",
            "c",
            7,
            Instant,
            "set",
            1,
            new SeatKey(1, 2),
            1
        );

    private static async Task AssertNothingIsHeld(Holder row)
    {
        object?[] held =
        [
            row.Text,
            row.Letter,
            row.Tiny,
            row.Small,
            row.Whole,
            row.Large,
            row.Single,
            row.Real,
            row.Price,
            row.Flag,
            row.Token,
            row.Instant,
            row.Wall,
            row.Day,
            row.Hour,
            row.Document,
            row.Exact,
            row.Code,
            row.Rank,
            row.Seen,
            row.OwnerId,
            row.SeatRow,
            row.SeatColumn,
            row.StudentId,
        ];

        await Assert.That(held.Where(x => x is not null)).IsEmpty();
    }
}
