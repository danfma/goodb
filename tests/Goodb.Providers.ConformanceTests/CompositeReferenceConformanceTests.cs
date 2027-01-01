using Goodb.Abstractions.Entities;
using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Seating;
using Microsoft.Data.Sqlite;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A reference to an entity with a composite key (040). The seats share their row or their column, so that a statement
/// that leaves a part of the key out gives another answer.
/// </summary>
public sealed class CompositeReferenceConformanceTests
{
    // SQLITE_CONSTRAINT_CHECK.
    private const int CheckConstraintFailed = 275;

    private static readonly SeatKey A1 = new(1, 1);
    private static readonly SeatKey A2 = new(1, 2);
    private static readonly SeatKey B1 = new(2, 1);

    [Test]
    public async Task A_parameter_holds_every_part_of_the_key()
    {
        await Expect(
            async session =>
                [
                    Listed((await session.TicketsOf(A1).ToListAsync()).Select(x => x.Id)),
                    Listed((await session.TicketsOf(A2).ToListAsync()).Select(x => x.Id)),
                    Listed((await session.TicketsOf(B1).ToListAsync()).Select(x => x.Id)),
                    Listed((await session.TicketsNotOf(A1).ToListAsync()).Select(x => x.Id)),
                    Listed((await session.TicketsOfOptional(B1).ToListAsync()).Select(x => x.Id)),
                    Listed((await session.TicketsOfOptional(null).ToListAsync()).Select(x => x.Id)),
                    Listed((await session.TicketsByLet(A2).ToListAsync()).Select(x => x.Id)),
                ],
            "1",
            "2",
            "3",
            "2,3",
            "3",
            "1,2,3",
            "2"
        );
    }

    [Test]
    public async Task Two_references_are_equal_when_every_part_is()
    {
        await Expect(
            async session =>
            {
                await session.UpgradeTicket(1, A1);
                await session.UpgradeTicket(2, B1);

                return
                [
                    Listed(
                        (await session.TicketsUpgradedInPlace().ToListAsync()).Select(x => x.Id)
                    ),
                    Listed(
                        (await session.TicketsUpgradedElsewhere().ToListAsync()).Select(x => x.Id)
                    ),
                    Listed((await session.TicketsWithoutUpgrade().ToListAsync()).Select(x => x.Id)),
                ];
            },
            "1",
            "2",
            "3"
        );
    }

    [Test]
    public async Task A_part_is_read_from_the_row_and_a_member_of_the_target_through_a_join()
    {
        await Expect(
            async session =>
            {
                await session.UpgradeTicket(1, B1);

                var places = await session.TicketPlaces().ToListAsync();
                var labels = await session.TicketLabels().ToListAsync();
                var shapes = await session.TicketShapes().ToListAsync();

                return
                [
                    .. places.Select(x => $"{x.Id} {x.Row}.{x.Column} {x.UpRow}"),
                    .. labels.Select(x => $"{x.Id} {x.Label} {x.Upgrade}"),
                    .. shapes.Select(x =>
                        $"{x.Id} {x.Seat.Row}.{x.Seat.Column} {x.Seat.Label} {x.Seat.Hall.Id} {x.Upgrade?.Label}"
                    ),
                ];
            },
            "1 1.1 2",
            "2 1.2 ",
            "3 2.1 ",
            "1 a1 b1",
            "2 a2 ",
            "3 b1 ",
            "1 1.1 a1 1 b1",
            "2 1.2 a2 1 ",
            "3 2.1 b1 2 "
        );
    }

    [Test]
    public async Task A_join_compares_every_part()
    {
        await Expect(
            async session =>
            {
                await session.AddBooking(A1, 1, "one");
                await session.AddBooking(A2, 1, "two");

                var inner = await session.TicketsBesideBookings().ToListAsync();
                var left = await session.TicketsWithOrWithoutBooking().ToListAsync();

                return
                [
                    .. inner.Select(x => $"{x.Ticket} {x.Note}"),
                    .. left.Select(x => $"{x.Ticket} {x.Note}"),
                ];
            },
            "1 one",
            "2 two",
            "1 one",
            "2 two",
            "3 "
        );
    }

    [Test]
    public async Task Rows_are_ordered_by_the_parts_in_the_order_of_the_key()
    {
        await Expect(
            async session =>
                [Listed((await session.TicketsBySeatDescending().ToListAsync()).Select(x => x.Id))],
            "3,2,1"
        );
    }

    [Test]
    public async Task Writes_and_bindings_carry_every_part()
    {
        await Expect(
            async session =>
            {
                await session.MoveTicket(1, B1);
                await session.RemoveTicketsOf(A2);
                await session.AddSeatWithTicket(4, 2, 2, 1, "b2");
                await session.BookAndCheckIn(1, A2, 7);
                await session.AddCheckIn(2, new BookingKey(1, 2, 7));
                var checkIns = await session.CheckIns().ToListAsync();
                var places = await session.TicketPlaces().ToListAsync();

                return
                [
                    .. places.Select(x => $"{x.Id} {x.Row}.{x.Column}"),
                    .. checkIns.Select(x =>
                        $"{x.Id} {x.Row}.{x.Column} {x.Day} {x.Note} {x.Label}"
                    ),
                ];
            },
            "1 2.1",
            "3 2.1",
            "4 2.2",
            "1 1.2 7 walk-in a2",
            "2 1.2 7 walk-in a2"
        );
    }

    [Test]
    public async Task An_upsert_conflicts_on_every_part()
    {
        await Expect(
            async session =>
            {
                await session.Rebook(A1, 1, "first");
                await session.Rebook(A2, 1, "other column");
                await session.Rebook(B1, 1, "other row");
                await session.Rebook(A1, 2, "other day");
                await session.Rebook(A1, 1, "again");

                var first = await session.HoldSeat(1, A1, 1, "first");
                var second = await session.HoldSeat(2, A2, 1, "other column");
                var third = await session.HoldSeat(3, B1, 1, "other row");
                var again = await session.HoldSeat(4, A1, 1, "again");
                var holds = await session.HoldNotes().ToListAsync();
                var booking = await session.GetAsync<Booking>(new BookingKey(1, 1, 1));
                var others = await session.GetAsync<Booking>(new BookingKey(1, 2, 1));

                return
                [
                    $"{first} {second} {third} {again}",
                    .. holds.Select(x => $"{x.Id} {x.Label} {x.Day} {x.Note}"),
                    booking!.Note,
                    others!.Note,
                ];
            },
            "1 2 3 1",
            "1 a1 1 again",
            "2 a2 1 other column",
            "3 b1 1 other row",
            "again",
            "other column"
        );
    }

    [Test]
    public async Task Collections_of_a_composite_owner_and_of_composite_elements_are_read()
    {
        await Expect(
            async session =>
            {
                await session.UpgradeTicket(2, A1);
                var one = await session.AddNote(A1, "x");
                var two = await session.AddNote(A1, "y");
                var other = await session.AddNote(A2, "z");
                var third = await session.AddNote(B1, "w");

                var halls = await session.Halls().ToListAsync();
                var seats = await session.Seats().ToListAsync();

                return
                [
                    $"{one} {two} {other} {third}",
                    .. halls.Select(h =>
                        $"{h.Id}: {Listed(h.Seats.Select(s => $"{s.Row}.{s.Column} {s.Label}").Order())}"
                    ),
                    .. seats.Select(s =>
                        $"{s.Label}: {Listed(s.Tickets.Select(x => x.Id).Order())};"
                        + $"{Listed(s.Upgrades.Select(x => x.Id).Order())};"
                        + Listed(s.Notes.Select(x => $"{x.Position}{x.Text}"))
                    ),
                    Listed((await session.SeatsWithTickets(1).ToListAsync()).Select(x => x.Label)),
                ];
            },
            "0 1 0 0",
            "1: 1.1 a1,1.2 a2",
            "2: 2.1 b1",
            "a1: 1;2;0x,1y",
            "a2: 2;;0z",
            "b1: 3;;0w",
            "a1,a2,b1"
        );
    }

    [Test]
    public async Task Collections_told_apart_and_ordered_keep_every_part()
    {
        await Expect(
            async session =>
            {
                await session.AddRound(1);
                // Ranked against the order of the seats, so that 'order:' is what orders.
                await session.AddStop(1, A1, 3);
                await session.AddStop(1, A2, 2);
                await session.AddStop(1, B1, 1);
                await session.AddVisit(1, A1);
                await session.AddVisit(1, A2);
                await session.AddVisit(1, B1);
                // One code for each seat: a key over one part of the owner would refuse two of them.
                await session.AddTag(1, A1, "vip");
                await session.AddTag(2, A2, "vip");
                await session.AddTag(3, B1, "vip");

                var round = (await session.Rounds().ToListAsync()).Single();
                var seats = await session.TaggedSeats().ToListAsync();

                return
                [
                    Listed(round.Stops.Select(x => $"{x.Seat.Row}.{x.Seat.Column}")),
                    Listed(round.Visits.Select(x => $"{x.Seat.Row}.{x.Seat.Column}").Order()),
                    .. seats.Select(x => $"{x.Label} {x.Tags["vip"].Id} {x.Tags.Count}"),
                ];
            },
            "2.1,1.2,1.1",
            "1.1,1.2,2.1",
            "a1 1 1",
            "a2 2 1",
            "b1 3 1"
        );
    }

    [Test]
    public async Task An_insert_that_overwrites_writes_every_part_of_a_reference()
    {
        await Expect(
            async session =>
            {
                await session.AddPlan(1, 1, "a");
                await session.AddPlan(1, 2, "same code");
                await session.AddPlan(2, 1, "same serial");
                await session.Print(new PlanKey(1, 1));
                await session.ImportPrintout(40, 5, new PlanKey(1, 2));
                await session.ImportPrintout(41, 6, new PlanKey(2, 1));

                var printouts = await session.Printouts().ToListAsync();

                return
                [
                    .. printouts
                        .Where(x => x.Id >= 40)
                        .Select(x => $"{x.Id} {x.Revision} {x.Code}.{x.Serial} {x.Title}"),
                    Listed(printouts.Where(x => x.Id < 40).Select(x => $"{x.Code}.{x.Serial}")),
                ];
            },
            "40 5 1.2 same code",
            "41 6 2.1 same serial",
            "1.1"
        );
    }

    [Test]
    public async Task An_entity_is_read_by_its_key_and_equal_by_every_part()
    {
        await Expect(
            async session =>
            {
                var first = (await session.GetAsync(A1))!;
                var again = (await session.GetAsync(A1))!;
                var sameRow = (await session.GetAsync(A2))!;
                var sameColumn = (await session.GetAsync(B1))!;
                var ticket = (await session.GetAsync(new TicketKey(2)))!;

                return
                [
                    $"{first.Label} {sameRow.Label} {sameColumn.Label}",
                    $"{first.Equals(again)} {first.Equals(sameRow)} {first.Equals(sameColumn)}",
                    $"{first.GetHashCode() == again.GetHashCode()}",
                    $"{ticket.Seat.Row}.{ticket.Seat.Column} {ticket.Upgrade is null}",
                    await Refusal(async () => await session.GetAsync(new WrongSeatKey())),
                ];
            },
            "a1 a2 b1",
            "True False False",
            "True",
            "1.2 True",
            "ArgumentException Goodb.Providers.ConformanceTests.Schema.Seating.SeatKey"
        );
    }

    [Test]
    public async Task The_database_refuses_a_reference_to_no_row_and_half_of_an_optional_one()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await Seed(session);

            return
            [
                // Each part is that of a seat, and the two are of none.
                await Outcome(async () => await session.AddTicket(8, new SeatKey(2, 2))),
                await Outcome(async () => await session.MoveTicket(1, new SeatKey(2, 2))),
                await Outcome(async () =>
                    await harness.ExecuteAsync(
                        $"UPDATE {Table(harness)} SET upgrade_row = 1 WHERE id = 1"
                    )
                ),
                await Outcome(async () =>
                    await harness.ExecuteAsync(
                        $"UPDATE {Table(harness)} SET upgrade_column = 1 WHERE id = 1"
                    )
                ),
            ];
        });

        var expected = new[] { "refused", "refused", "refused", "refused" };

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    // What the build refuses of a literal 'null' (ORM636) is what the CHECK of the table refuses of a value that is missing.
    [Test]
    public async Task The_check_refuses_a_missing_part_beside_a_value_in_every_way_to_write_it()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await Seed(session);

            return
            [
                await CheckOutcome(async () => await session.UpgradeByParts(1, null, 1)),
                await CheckOutcome(async () => await session.UpgradeByParts(1, 1, null)),
                await CheckOutcome(async () => await session.AddUpgradedTicket(8, A1, null, 1)),
                await CheckOutcome(async () => await session.AddOrUpgradeTicket(1, A1, null, 1)),
                await CheckOutcome(async () => await session.UpgradeOrAddTicket(1, A1, null, 1)),
                await CheckOutcome(async () => await session.UpgradeOrAddTicket(9, A1, null, 1)),
                await CheckOutcome(async () => await session.UpgradeByParts(1, 1, 1)),
                await CheckOutcome(async () => await session.UpgradeByParts(1, null, null)),
                await CheckOutcome(async () => await session.UpgradeByParts(2, 1, 1)),
                await CheckOutcome(async () => await session.UpgradeToLiterals(2)),
                Listed((await session.TicketsWithoutUpgrade().ToListAsync()).Select(x => x.Id)),
            ];
        });

        var expected = Enumerable
            .Repeat("refused by the check", 6)
            .Concat(Enumerable.Repeat("accepted", 4))
            .Append("1,2,3")
            .ToArray();

        await Assert.That(string.Join("|", postgres)).IsEqualTo(string.Join("|", expected));
        await Assert.That(string.Join("|", sqlite)).IsEqualTo(string.Join("|", expected));
    }

    private static string Table(ProviderHarness harness) =>
        harness.ConnectionString.StartsWith("Data Source", StringComparison.Ordinal)
            ? "seating_ticket"
            : "seating.ticket";

    private static async Task Expect(Func<ISession, Task<string[]>> read, params string[] expected)
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await Seed(session);

            return await read(session);
        });

        await Assert.That(string.Join("|", postgres)).IsEqualTo(string.Join("|", expected));
        await Assert.That(string.Join("|", sqlite)).IsEqualTo(string.Join("|", expected));
    }

    private static async Task Seed(ISession session)
    {
        await session.AddHall(1);
        await session.AddHall(2);
        await session.AddSeat(1, 1, 1, "a1");
        await session.AddSeat(1, 2, 1, "a2");
        await session.AddSeat(2, 1, 2, "b1");
        await session.AddTicket(1, A1);
        await session.AddTicket(2, A2);
        await session.AddTicket(3, B1);
    }

    private static string Listed<T>(IEnumerable<T> values) => string.Join(",", values);

    private static async Task<string> Refusal(Func<Task> read)
    {
        try
        {
            await read();

            return "read";
        }
        catch (ArgumentException exception)
        {
            var named = exception.Message.Contains(typeof(SeatKey).FullName!)
                ? typeof(SeatKey).FullName
                : exception.Message;

            return $"{nameof(ArgumentException)} {named}";
        }
    }

    private static async Task<string> Outcome(Func<Task> write)
    {
        try
        {
            await write();

            return "accepted";
        }
        catch (System.Data.Common.DbException)
        {
            return "refused";
        }
    }

    private static async Task<string> CheckOutcome(Func<Task> write)
    {
        try
        {
            await write();

            return "accepted";
        }
        catch (PostgresException exception)
            when (exception.SqlState == PostgresErrorCodes.CheckViolation)
        {
            return "refused by the check";
        }
        catch (SqliteException exception)
            when (exception.SqliteExtendedErrorCode == CheckConstraintFailed)
        {
            return "refused by the check";
        }
    }

    private readonly record struct WrongSeatKey : IEntityKey<Seat>;
}
