using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Tally;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// <c>returning</c> on an <c>update</c> or a <c>delete</c>: not finding the row is an ordinary result, which gives null.
/// </summary>
public sealed class ReturningNoRowConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task No_row_gives_null_in_every_shape(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert.That(await session.BumpRow(9)).IsNull();
        await Assert.That(await session.BumpCount(9)).IsNull();
        await Assert.That(await session.BumpLabel(9)).IsNull();
        await Assert.That(await session.BumpShape(9)).IsNull();
        await Assert.That(await session.DropRow(9)).IsNull();
        await Assert.That(await session.DropCount(9)).IsNull();
        await Assert.That(await session.Tallies.Bump(9)).IsNull();
        await Assert.That(await session.Tallies.Drop(9)).IsNull();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_row_gives_its_value_in_every_shape(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddTally(1, 0);
        await session.AddTally(2, 5);

        await Assert.That((await session.BumpRow(1))!.N).IsEqualTo(1);
        await Assert.That(await session.BumpCount(1)).IsEqualTo(2);
        await Assert.That(await session.BumpLabel(1)).IsEqualTo("new");
        await Assert.That((await session.BumpShape(1))!.N).IsEqualTo(4);
        await Assert.That(await session.Tallies.Bump(1)).IsEqualTo(5);
        await Assert.That((await session.Tallies.Drop(1))!.N).IsEqualTo(5);
        await Assert.That(await session.DropCount(2)).IsEqualTo(5);
        await session.AddTally(3, 7);
        await Assert.That((await session.DropRow(3))!.N).IsEqualTo(7);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Several_rows_all_change_and_all_of_them_come_back(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddTally(1, 1);
        await session.AddTally(2, 2);
        await session.AddTally(3, 3);

        var returned = await session.BumpFrom(2);

        await Assert.That(returned).IsEquivalentTo([2, 3]);
        await Assert.That(await Stored(session)).IsEquivalentTo(["1 1", "2 102", "3 103"]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task No_row_leaves_the_transaction_of_the_caller_able_to_commit(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await using (var transaction = await session.BeginTransactionAsync())
        {
            await session.AddTally(1, 1);

            await Assert.That(await session.BumpCount(9)).IsNull();
            await Assert.That(await session.DropRow(9)).IsNull();
            await Assert.That(await session.Tallies.Bump(9)).IsNull();
            await session.AddTally(2, 2);
            await transaction.CommitAsync();
        }

        await Assert.That(await Stored(session)).IsEquivalentTo(["1 1", "2 2"]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_binding_that_finds_no_row_fails_and_nothing_is_kept(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert
            .That(async () => await session.CopyBumped(1, 9, 2))
            .Throws<InvalidOperationException>();

        await Assert.That(await Stored(session)).IsEmpty();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_binding_that_finds_no_row_forbids_the_commit_of_the_caller(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await using (var transaction = await session.BeginTransactionAsync())
        {
            await Assert
                .That(async () => await session.CopyBumped(1, 9, 2))
                .Throws<InvalidOperationException>();

            await Assert
                .That(async () => await transaction.CommitAsync())
                .Throws<InvalidOperationException>();
        }

        await Assert.That(await Stored(session)).IsEmpty();
    }

    // As in a batch: how the statements are grouped is of Goodb.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_binding_without_a_block_that_finds_no_row_forbids_the_commit(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await using (var transaction = await session.BeginTransactionAsync())
        {
            await session.AddTally(1, 1);

            await Assert
                .That(async () => await session.BumpAndCopy(9, 2))
                .Throws<InvalidOperationException>();

            await Assert
                .That(async () => await transaction.CommitAsync())
                .Throws<InvalidOperationException>();
        }

        await Assert.That(await Stored(session)).IsEmpty();
    }

    [Test]
    [Arguments("postgres", false)]
    [Arguments("postgres", true)]
    [Arguments("sqlite", false)]
    [Arguments("sqlite", true)]
    public async Task A_last_statement_that_finds_no_row_gives_null_and_keeps_the_bindings(
        string provider,
        bool inTransaction
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await using var transaction = inTransaction ? await session.BeginTransactionAsync() : null;

        var bumped = await session.AddAndBump(1, 9);

        if (transaction is not null)
        {
            await transaction.CommitAsync();
        }

        await Assert.That(bumped).IsNull();
        await Assert.That(await Stored(session)).IsEquivalentTo(["1 0"]);
    }

    // Nothing was sent to the database, so there is no failed statement to remember.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_call_refused_before_it_is_sent_leaves_the_transaction_able_to_commit(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await using (var transaction = await session.BeginTransactionAsync())
        {
            await session.AddTally(1, 1);

            await Assert
                .That(async () => await session.PageOfTallies(-1).ToListAsync())
                .Throws<ArgumentOutOfRangeException>();

            await Assert
                .That(async () => await session.AddAndStamp(2, DateTime.UtcNow))
                .Throws<ArgumentException>();

            await transaction.CommitAsync();
        }

        await Assert.That(await Stored(session)).IsEquivalentTo(["1 1"]);
    }

    // A database made by someone else can keep an insert from happening without failing its statement.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_insert_that_a_trigger_suppresses_throws_and_forbids_the_commit(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);

        await harness.ExecuteAsync(
            provider == "postgres"
                ? """
                CREATE FUNCTION skip_nine() RETURNS trigger LANGUAGE plpgsql AS
                  $$ BEGIN IF NEW.id = 9 THEN RETURN NULL; END IF; RETURN NEW; END $$;
                CREATE TRIGGER skip_nine BEFORE INSERT ON tally.tally FOR EACH ROW EXECUTE FUNCTION skip_nine();
                """
                : """
                CREATE TRIGGER skip_nine BEFORE INSERT ON "tally.tally" WHEN NEW.id = 9 BEGIN SELECT RAISE(IGNORE); END
                """
        );

        await using var session = await harness.Factory.OpenSessionAsync();

        await using (var transaction = await session.BeginTransactionAsync())
        {
            await session.AddTally(1, 1);

            await Assert
                .That(async () => await session.AddTally(9, 9))
                .Throws<InvalidOperationException>();

            await Assert
                .That(async () => await transaction.CommitAsync())
                .Throws<InvalidOperationException>();
        }

        await Assert.That(await Stored(session)).IsEmpty();
    }

    private static async Task<List<string>> Stored(ISession session) =>
        (await session.TalliesInOrder().ToListAsync()).ConvertAll(x => $"{x.Id} {x.N}");
}
