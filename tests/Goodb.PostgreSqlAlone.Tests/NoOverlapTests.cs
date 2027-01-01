using Goodb.Abstractions.Sessions;
using Goodb.PostgreSqlAlone.Tests.Schema.RefusedOnSqlite.Stays;
using Goodb.Provider.PostgreSql;
using Goodb.Testing.PostgreSql;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.PostgreSqlAlone.Tests;

/// <summary>108: what a table with a <c>postgres::no_overlap</c> takes and refuses, through units.</summary>
public sealed class NoOverlapTests
{
    private const string OfBookings = "booking_room_id_starts_ends_excl";

    private const string OfLeaves = "leave_person_job_first_day_last_day_excl";

    [Test]
    public async Task Two_bookings_of_a_room_never_share_a_moment()
    {
        await using var database = await StaysDatabase.CreateAsync();
        await using var session = await database.OpenAsync();
        await session.Book(1, 1, At(10), At(12));

        // One begins when the other ends, and another room is free.
        await session.Book(2, 1, At(12), At(13));
        await session.Book(3, 2, At(11), At(12));

        var refusal = await RefusalOf(() => session.Book(4, 1, At(11), At(11, 30)));

        await Assert.That(refusal.SqlState).IsEqualTo(PostgresErrorCodes.ExclusionViolation);
        await Assert.That(refusal.ConstraintName).IsEqualTo(OfBookings);
    }

    [Test]
    public async Task A_period_without_an_end_holds_from_its_start_on()
    {
        await using var database = await StaysDatabase.CreateAsync();
        await using var session = await database.OpenAsync();
        await session.Book(1, 1, At(13), null);
        await session.Book(2, 1, At(10), At(13));

        await Overlaps(() => session.Book(3, 1, At(10).AddYears(4), At(11).AddYears(4)));
    }

    [Test]
    public async Task A_period_of_no_length_and_one_that_ends_before_it_starts_are_of_the_check()
    {
        await using var database = await StaysDatabase.CreateAsync();
        await using var session = await database.OpenAsync();

        foreach (var end in new[] { At(10), At(9) })
        {
            var refusal = await RefusalOf(() => session.Book(1, 1, At(10), end));

            await Assert.That(refusal.SqlState).IsEqualTo(PostgresErrorCodes.CheckViolation);
            await Assert.That(refusal.ConstraintName).IsEqualTo("booking_check");
        }
    }

    [Test]
    public async Task What_the_condition_leaves_out_holds_nothing_until_it_is_taken_back()
    {
        await using var database = await StaysDatabase.CreateAsync();
        await using var session = await database.OpenAsync();
        await session.Book(1, 1, At(10), At(12));
        await session.Cancel(1, At(9));
        await session.Book(2, 1, At(10), At(12));

        await Overlaps(() => session.Cancel(1, null));
    }

    [Test]
    public async Task Rows_with_nothing_to_have_alike_never_overlap()
    {
        await using var database = await StaysDatabase.CreateAsync();
        await using var session = await database.OpenAsync();

        await session.Book(1, null, At(10), At(12));
        await session.Book(2, null, At(10), At(12));

        await session.AddShift(1, null, null, Clock(8), Clock(12));
        await session.AddShift(2, null, null, Clock(8), Clock(12));
    }

    [Test]
    public async Task A_reference_of_two_columns_is_compared_by_both()
    {
        await using var database = await StaysDatabase.CreateAsync();
        await using var session = await database.OpenAsync();
        await session.AddShift(1, 1, 1, Clock(8), Clock(12));
        await session.AddShift(2, 1, 2, Clock(8), Clock(12));
        await session.AddShift(3, 1, 1, Clock(12), Clock(16));

        var refusal = await RefusalOf(() => session.AddShift(4, 1, 1, Clock(11), Clock(13)));

        await Assert.That(refusal.SqlState).IsEqualTo(PostgresErrorCodes.ExclusionViolation);

        await Assert
            .That(refusal.ConstraintName)
            .IsEqualTo("shift_desk_hall_desk_number_begins_finishes_excl");
    }

    [Test]
    public async Task The_last_day_of_a_period_is_free()
    {
        await using var database = await StaysDatabase.CreateAsync();
        await using var session = await database.OpenAsync();
        await session.Close(1, "a", Day(10), Day(12));
        await session.Close(2, "b", Day(12), Day(14));

        await Overlaps(() => session.Close(3, "c", Day(11), Day(12)));
        var empty = await RefusalOf(() => session.Close(4, "d", Day(20), Day(20)));

        await Assert.That(empty.SqlState).IsEqualTo(PostgresErrorCodes.CheckViolation);
    }

    [Test]
    public async Task The_last_day_of_a_leave_is_taken()
    {
        await using var database = await StaysDatabase.CreateAsync();
        await using var session = await database.OpenAsync();
        await session.AskLeave(1, 1, "a", Day(10), Day(12), refused: false);

        var refusal = await RefusalOf(() =>
            session.AskLeave(2, 1, "a", Day(12), Day(14), refused: false)
        );

        await Assert.That(refusal.SqlState).IsEqualTo(PostgresErrorCodes.ExclusionViolation);
        await Assert.That(refusal.ConstraintName).IsEqualTo(OfLeaves);

        // A leave of one day is one, before, on and after the other.
        await Overlaps(() => session.AskLeave(2, 1, "a", Day(12), Day(12), refused: false));
        await Overlaps(() => session.AskLeave(2, 1, "a", Day(8), Day(10), refused: false));
        await session.AskLeave(3, 1, "a", Day(13), Day(13), refused: false);
        await session.AskLeave(4, 1, "a", Day(9), Day(9), refused: false);
        await Overlaps(() => session.AskLeave(5, 1, "a", Day(13), Day(13), refused: false));
    }

    [Test]
    public async Task A_leave_is_compared_by_both_members_and_by_the_rows_of_the_condition()
    {
        await using var database = await StaysDatabase.CreateAsync();
        await using var session = await database.OpenAsync();
        await session.AskLeave(1, 1, "a", Day(10), Day(12), refused: false);
        await session.AskLeave(2, 1, "b", Day(10), Day(12), refused: false);
        await session.AskLeave(3, 2, "a", Day(10), Day(12), refused: false);
        await session.AskLeave(4, 1, "a", Day(10), Day(12), refused: true);

        await Overlaps(() => session.AskLeave(5, 2, "a", Day(12), Day(13), refused: false));
    }

    [Test]
    public async Task A_leave_without_a_last_day_has_no_end_and_none_ends_before_it_begins()
    {
        await using var database = await StaysDatabase.CreateAsync();
        await using var session = await database.OpenAsync();
        await session.AskLeave(1, 1, "a", Day(20), null, refused: false);
        await session.AskLeave(2, 1, "a", Day(10), Day(19), refused: false);

        await Overlaps(() =>
            session.AskLeave(3, 1, "a", Day(1).AddYears(5), Day(1).AddYears(5), refused: false)
        );

        var refusal = await RefusalOf(() =>
            session.AskLeave(4, 2, "a", Day(12), Day(10), refused: false)
        );

        await Assert.That(refusal.SqlState).IsEqualTo(PostgresErrorCodes.CheckViolation);
        await Assert.That(refusal.ConstraintName).IsEqualTo("leave_check");
    }

    // Npgsql writes the largest day as 'infinity', which has no day after it for PostgreSQL to move the end to.
    [Test]
    public async Task The_largest_day_may_be_the_last_one_and_the_first()
    {
        await using var database = await StaysDatabase.CreateAsync();
        await using var session = await database.OpenAsync();
        await session.AskLeave(1, 1, "a", Day(10), DateOnly.MaxValue, refused: false);

        await Assert
            .That(await database.LastDayAsync(1))
            .IsEqualTo("infinity [2027-03-10,infinity]");

        await Overlaps(() =>
            session.AskLeave(2, 1, "a", DateOnly.MaxValue, DateOnly.MaxValue, refused: false)
        );

        await Overlaps(() =>
            session.AskLeave(2, 1, "a", new DateOnly(9999, 12, 30), null, refused: false)
        );

        await session.AskLeave(2, 1, "a", Day(1), Day(9), refused: false);

        // The day before it is a day as any other.
        await session.AskLeave(3, 2, "a", Day(10), DateOnly.MaxValue.AddDays(-1), refused: false);
        await session.AskLeave(4, 2, "a", DateOnly.MaxValue, DateOnly.MaxValue, refused: false);

        await Assert
            .That(await database.LastDayAsync(3))
            .IsEqualTo("9999-12-30 [2027-03-10,9999-12-31)");
    }

    [Test]
    public async Task One_without_a_start_is_no_period_where_the_condition_asks_for_it()
    {
        await using var database = await StaysDatabase.CreateAsync();
        await using var session = await database.OpenAsync();
        await session.Close(1, "a", null, null);
        await session.Close(2, "b", null, Day(12));
        await session.Close(3, "c", Day(10), null);

        await Overlaps(() => session.Close(4, "d", Day(30), null));
    }

    [Test]
    public async Task Discarding_leaves_out_what_overlaps_and_not_what_the_check_refuses()
    {
        await using var database = await StaysDatabase.CreateAsync();
        await using var session = await database.OpenAsync();

        await Assert.That(await session.BookIfFree(1, 1, At(10), At(12))).IsNotNull();
        await Assert.That(await session.BookIfFree(2, 1, At(11), At(13))).IsNull();

        var written = await session.BookThoseFree([
            new BookingRow(3, 1, At(14), At(16)),
            new BookingRow(4, 1, At(15), At(17)),
            new BookingRow(5, 1, At(16), At(17)),
        ]);

        await Assert.That(string.Join(",", written.Order())).IsEqualTo("3,5");

        var empty = await RefusalOf(async () => await session.BookIfFree(6, 1, At(20), At(20)));

        await Assert.That(empty.SqlState).IsEqualTo(PostgresErrorCodes.CheckViolation);
    }

    [Test]
    public async Task An_update_by_another_key_does_not_answer_for_a_period()
    {
        await using var database = await StaysDatabase.CreateAsync();
        await using var session = await database.OpenAsync();
        await session.CloseOrMove(1, "a", Day(1), Day(3));
        await session.CloseOrMove(2, "b", Day(5), Day(7));
        await session.CloseOrMove(3, "b", Day(3), Day(5));

        await Overlaps(() => session.CloseOrMove(4, "b", Day(2), Day(4)));
        await Overlaps(() => session.CloseOrMove(4, "c", Day(2), Day(3)));
    }

    // As the guide says: the first goes far away, the second takes its place, and the first comes to that of the second.
    [Test]
    public async Task Two_periods_are_exchanged_in_three_steps_and_not_in_two()
    {
        await using var database = await StaysDatabase.CreateAsync();
        await using var session = await database.OpenAsync();
        await session.Book(1, 1, At(10), At(12));
        await session.Book(2, 1, At(12), At(14));

        await Overlaps(() => session.MoveBooking(1, At(12), At(14)));

        await using var transaction = await session.BeginTransactionAsync();
        await session.MoveBooking(1, At(10).AddYears(500), At(12).AddYears(500));
        await session.MoveBooking(2, At(10), At(12));
        await session.MoveBooking(1, At(12), At(14));
        await transaction.CommitAsync();
    }

    [Test]
    public async Task Of_those_that_race_with_a_discard_one_has_the_row_and_none_fails()
    {
        await using var database = await StaysDatabase.CreateAsync();

        for (var round = 0; round < 10; round++)
        {
            var day = At(10).AddDays(round);
            var first = round * 100;

            var won = await RaceAsync(
                database,
                async (session, racer) =>
                    await session.BookIfFree(first + racer, 1, day, day.AddHours(1)) is not null
            );

            await Assert.That(won.Count(x => x)).IsEqualTo(1);
        }
    }

    [Test]
    public async Task Of_those_that_lock_the_room_first_one_has_the_row_and_none_is_in_a_deadlock()
    {
        await using var database = await StaysDatabase.CreateAsync();

        for (var round = 0; round < 10; round++)
        {
            var day = At(10).AddDays(round);
            var first = round * 100;

            var states = await RaceAsync(
                database,
                async (session, racer) =>
                {
                    await using var transaction = await session.BeginTransactionAsync();

                    try
                    {
                        await session.LockRoom(1);
                        await session.Book(first + racer, 1, day, day.AddHours(1));
                        await transaction.CommitAsync();

                        return "";
                    }
                    catch (PostgresException refusal)
                    {
                        return refusal.SqlState;
                    }
                }
            );

            await Assert.That(states.Count(x => x == "")).IsEqualTo(1);

            await Assert
                .That(states.Where(x => x != "").Distinct())
                .IsEquivalentTo([PostgresErrorCodes.ExclusionViolation]);
        }
    }

    [Test]
    public async Task A_table_that_is_there_already_is_left_as_it_is()
    {
        await using var database = await PostgresDatabase.CreateAsync();
        await using var source = NpgsqlDataSource.Create(database.ConnectionString);

        await using (
            var before = source.CreateCommand(
                """
                CREATE SCHEMA stays;
                CREATE TABLE stays.closing
                  (id int PRIMARY KEY, code text NOT NULL, first_day date, open_again date);
                """
            )
        )
        {
            await before.ExecuteNonQueryAsync();
        }

        await GoodbPostgres.EnsureCreatedAsync(database.ConnectionString);
        await GoodbPostgres.EnsureCreatedAsync(database.ConnectionString);

        await using var asked = source.CreateCommand(
            "SELECT string_agg(conname, ',' ORDER BY conname) FROM pg_constraint WHERE contype = 'x'"
        );

        await Assert
            .That((string?)await asked.ExecuteScalarAsync())
            .IsEqualTo($"{OfBookings},{OfLeaves},shift_desk_hall_desk_number_begins_finishes_excl");
    }

    private static async Task<IReadOnlyList<T>> RaceAsync<T>(
        StaysDatabase database,
        Func<ISession, int, Task<T>> run
    )
    {
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var racers = Enumerable
            .Range(0, 8)
            .Select(async racer =>
            {
                await using var session = await database.OpenAsync();
                await start.Task;

                return await run(session, racer);
            })
            .ToList();

        start.SetResult();

        return await Task.WhenAll(racers);
    }

    private static async Task Overlaps(Func<ValueTask<int>> write) =>
        await Assert
            .That((await RefusalOf(write)).SqlState)
            .IsEqualTo(PostgresErrorCodes.ExclusionViolation);

    private static Task<PostgresException> RefusalOf(Func<ValueTask<int>> write) =>
        RefusalOf(async () =>
        {
            _ = await write();
        });

    private static async Task<PostgresException> RefusalOf(Func<Task> write) =>
        (await Assert.That(write).Throws<PostgresException>())!;

    private static DateTime At(int hour, int minute = 0) =>
        new(2027, 3, 1, hour, minute, 0, DateTimeKind.Utc);

    private static DateTime Clock(int hour) => new(2027, 3, 1, hour, 0, 0);

    private static DateOnly Day(int day) => new(2027, 3, day);

    // Two rooms and two desks.
    private sealed class StaysDatabase(PostgresDatabase database, ISessionFactory factory)
        : IAsyncDisposable
    {
        public ValueTask<ISession> OpenAsync() => factory.OpenSessionAsync();

        /// <summary>The last day of a leave as the table has it, and the range that the rule makes of it.</summary>
        public async Task<string?> LastDayAsync(int leave)
        {
            await using var source = NpgsqlDataSource.Create(database.ConnectionString);

            await using var asked = source.CreateCommand(
                "SELECT last_day::text || ' ' || daterange(first_day, last_day, '[]')::text "
                    + $"FROM stays.leave WHERE id = {leave}"
            );

            return (string?)await asked.ExecuteScalarAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await factory.DisposeAsync();
            await database.DisposeAsync();
        }

        public static async Task<StaysDatabase> CreateAsync()
        {
            var database = await PostgresDatabase.CreateAsync();
            await GoodbPostgres.EnsureCreatedAsync(database.ConnectionString);
            var factory = GoodbPostgres.CreateSessionFactory(database.ConnectionString);
            await using var session = await factory.OpenSessionAsync();
            await session.AddRoom(1, "one");
            await session.AddRoom(2, "two");
            await session.AddDesk(1, 1);
            await session.AddDesk(1, 2);

            return new StaysDatabase(database, factory);
        }
    }
}
