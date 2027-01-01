using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// What the guide "SQL Of Your Own" says, on the databases it says it of: a session runs SQL that the application
/// writes, with a typed result, in its transaction.
/// </summary>
public sealed class OwnSqlConformanceTests
{
    private const string Create =
        "CREATE TABLE jobs (id integer PRIMARY KEY, payload text, taken_by text)";

    private const string Fill =
        "INSERT INTO jobs (id, payload) VALUES (1, 'a'), (2, NULL), (3, 'c')";

    private const string Take = """
        SELECT id, payload FROM jobs
        WHERE taken_by IS NULL
        ORDER BY id
        LIMIT $1
        FOR UPDATE SKIP LOCKED
        """;

    private const string Mark = "UPDATE jobs SET taken_by = $2 WHERE id = $1";

    private sealed record Job(int Id, string? Payload);

    [Test]
    public async Task Two_sessions_take_jobs_of_their_own()
    {
        await using var harness = await ProviderHarness.CreateEmptyAsync("postgres");
        await harness.ExecuteAsync(Create);
        await harness.ExecuteAsync(Fill);
        await using var first = await harness.Factory.OpenSessionAsync();
        await using var second = await harness.Factory.OpenSessionAsync();

        await using var firstTransaction = await first.BeginTransactionAsync();
        var taken = await TakeAsync(first, 2);
        await using var secondTransaction = await second.BeginTransactionAsync();
        var rest = await TakeAsync(second, 2);

        foreach (var job in taken)
        {
            await MarkAsync(first, job.Id, "first");
        }

        await firstTransaction.CommitAsync();
        await secondTransaction.CommitAsync();

        await Assert.That(taken).IsEquivalentTo([new Job(1, "a"), new Job(2, null)]);
        await Assert.That(rest).IsEquivalentTo([new Job(3, "c")]);
        await Assert.That(await TakeAsync(first, 5)).IsEquivalentTo([new Job(3, "c")]);
    }

    [Test]
    public async Task What_is_written_is_undone_with_the_transaction()
    {
        await using var harness = await ProviderHarness.CreateEmptyAsync("postgres");
        await harness.ExecuteAsync(Create);
        await harness.ExecuteAsync(Fill);
        await using var session = await harness.Factory.OpenSessionAsync();

        await using (await session.BeginTransactionAsync())
        {
            await Assert.That(await MarkAsync(session, 1, "gone")).IsEqualTo(1);
        }

        await Assert.That((await TakeAsync(session, 1))[0].Id).IsEqualTo(1);
    }

    [Test]
    public async Task SQLite_takes_the_placeholders_of_its_own()
    {
        await using var harness = await ProviderHarness.CreateEmptyAsync("sqlite");
        await harness.ExecuteAsync(Create);
        await harness.ExecuteAsync(Fill);
        await using var session = await harness.Factory.OpenSessionAsync();

        var written = await session.ExecuteWriteAsync(
            new SqlStatement(
                "UPDATE jobs SET taken_by = @p2 WHERE id = @p1",
                parameters =>
                {
                    parameters.Write(1, 1);
                    parameters.Write(2, "worker");
                }
            )
        );

        var free = await session
            .QueryAsync(
                new CompiledQuery<Job>(
                    new SqlStatement(
                        "SELECT id, payload FROM jobs WHERE taken_by IS NULL ORDER BY id LIMIT @p1",
                        parameters => parameters.Write(1, 1)
                    ),
                    static row => Read(row)
                )
            )
            .SingleOrDefaultAsync();

        await Assert.That(written).IsEqualTo(1);

        await Assert.That(free).IsEqualTo(new Job(2, null));
    }

    [Test]
    [Arguments("postgres", "$1", "$2")]
    [Arguments("sqlite", "@p1", "@p2")]
    public async Task A_parameter_is_the_one_of_its_number_in_any_order(
        string provider,
        string first,
        string second
    )
    {
        await using var harness = await ProviderHarness.CreateEmptyAsync(provider);
        await harness.ExecuteAsync(Create);
        await harness.ExecuteAsync(Fill);
        await using var session = await harness.Factory.OpenSessionAsync();

        var written = await session.ExecuteWriteAsync(
            new SqlStatement(
                $"UPDATE jobs SET id = {second} WHERE id = {first}",
                parameters =>
                {
                    parameters.Write(2, 9);
                    parameters.Write(1, 1);
                }
            )
        );

        await Assert.That(written).IsEqualTo(1);
    }

    [Test]
    public async Task Each_list_is_the_one_of_its_number_in_any_order()
    {
        await using var harness = await ProviderHarness.CreateEmptyAsync("postgres");
        await harness.ExecuteAsync(Create);
        await harness.ExecuteAsync(Fill);
        await using var session = await harness.Factory.OpenSessionAsync();

        var written = await session.ExecuteWriteAsync(
            new SqlStatement(
                "UPDATE jobs SET taken_by = $3 WHERE id = ANY($1) AND NOT id = ANY($2)",
                parameters =>
                {
                    parameters.Write(3, "worker");
                    parameters.WriteList<int>(2, [3]);
                    parameters.WriteArray<int>(1, [1, 3]);
                }
            )
        );

        await Assert.That(written).IsEqualTo(1);
        await Assert.That((await TakeAsync(session, 5)).Select(x => x.Id)).IsEquivalentTo([2, 3]);
    }

    [Test]
    public async Task A_number_that_is_left_out_is_an_error_and_not_the_value_of_another()
    {
        await using var harness = await ProviderHarness.CreateEmptyAsync("postgres");
        await harness.ExecuteAsync(Create);
        await harness.ExecuteAsync(Fill);
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert
            .That(async () =>
                await session.ExecuteWriteAsync(
                    new SqlStatement(Mark, parameters => parameters.Write(2, "worker"))
                )
            )
            .Throws<InvalidOperationException>();

        await Assert.That(await TakeAsync(session, 5)).Count().IsEqualTo(3);
    }

    private static Task<List<Job>> TakeAsync(ISession session, int count) =>
        session
            .QueryAsync(
                new CompiledQuery<Job>(
                    new SqlStatement(Take, parameters => parameters.Write(1, count)),
                    static row => Read(row)
                )
            )
            .ToListAsync();

    private static ValueTask<int> MarkAsync(ISession session, int id, string worker) =>
        session.ExecuteWriteAsync(
            new SqlStatement(
                Mark,
                parameters =>
                {
                    parameters.Write(1, id);
                    parameters.Write(2, worker);
                }
            )
        );

    private static Job Read(IFieldReader row) =>
        new(row.GetValue<int>(0), row.IsNull(1) ? null : row.GetValue<string>(1));
}
