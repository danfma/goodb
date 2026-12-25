using Goodb.Providers.ConformanceTests.Schema.Twice;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Constraints the generator would give one name are all there, and hold.</summary>
public sealed class SameNameConformanceTests
{
    [Test]
    public async Task Every_constraint_holds()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await session.AddBooking(1, 1, 1, 1);

            return
            [
                await Outcome(async () => await session.AddBooking(2, 0, 1, 2)),
                await Outcome(async () => await session.AddBooking(3, 30, 1, 3)),
                await Outcome(async () => await session.AddBooking(4, 1, 0, 4)),
                await Outcome(async () => await session.AddBooking(5, 1, 10, 5)),
                await Outcome(async () => await session.AddBooking(6, 1, 1, 1)),
                await Outcome(async () => await session.AddBooking(7, 2, 2, 7)),
            ];
        });

        var expected = new[] { "refused", "refused", "refused", "refused", "refused", "accepted" };

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    [Test]
    public async Task A_key_takes_the_name_its_member_gives_it()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var connection = new NpgsqlConnection(harness.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();

        command.CommandText =
            "SELECT conname FROM pg_constraint WHERE conrelid = 'twice.pass'::regclass AND contype = 'p'";

        await Assert.That(await command.ExecuteScalarAsync()).IsEqualTo("pass_identity");

        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddPass(3);
        await Assert.That((await session.GetAsync<Pass>(3))!.Id).IsEqualTo(3);
    }

    // PostgreSQL would give the key of the column the name of the unique constraint beside it.
    [Test]
    public async Task A_unique_constraint_that_repeats_the_key_does_not_name_it()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var connection = new NpgsqlConnection(harness.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();

        command.CommandText =
            "SELECT string_agg(conname, ',') FROM pg_constraint WHERE conrelid = 'twice.ticket'::regclass";

        await Assert.That(await command.ExecuteScalarAsync()).IsEqualTo("ticket_pkey");
    }

    [Test]
    public async Task A_written_name_is_kept_beside_the_generated_one_and_names_the_key_it_repeats()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var connection = new NpgsqlConnection(harness.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();

        command.CommandText =
            "SELECT string_agg(conname, ',' ORDER BY conname) FROM pg_constraint "
            + "WHERE conrelid = 'twice.seat'::regclass";

        await Assert
            .That(await command.ExecuteScalarAsync())
            .IsEqualTo("seat_check,seat_check_1,seat_identity");

        // The written name stays on what it was written on, and the generated one that came to it takes the number.
        command.CommandText =
            "SELECT pg_get_constraintdef(oid) FROM pg_constraint "
            + "WHERE conrelid = 'twice.seat'::regclass AND conname = 'seat_check'";

        await Assert.That(await command.ExecuteScalarAsync()).IsEqualTo("CHECK ((\"row\" < 9))");

        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert
            .That(await Outcome(async () => await session.AddSeat(1, 0)))
            .IsEqualTo("refused");

        await Assert
            .That(await Outcome(async () => await session.AddSeat(2, 9)))
            .IsEqualTo("refused");

        await Assert
            .That(await Outcome(async () => await session.AddSeat(3, 1)))
            .IsEqualTo("accepted");
    }

    private static async Task<string> Outcome(Func<Task> action)
    {
        try
        {
            await action();

            return "accepted";
        }
        catch (System.Data.Common.DbException)
        {
            return "refused";
        }
    }
}
