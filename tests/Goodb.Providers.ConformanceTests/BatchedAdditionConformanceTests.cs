using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Microsoft.Data.Sqlite;
using Npgsql;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// What a session admitted is what is sent (053): a batch takes no statement once a call took it to be sent.
/// </summary>
public sealed class BatchedAdditionConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_batch_that_was_sent_takes_no_statement(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var batch = new StatementBatch();
        batch.AddCount(new PreparedStatement("SELECT 1"));
        await session.ExecuteBatchAsync(batch);

        await Assert
            .That(() => batch.AddCount(new PreparedStatement("SELECT 2")))
            .Throws<InvalidOperationException>();

        await Assert
            .That(() => batch.AddRow(new PreparedStatement("SELECT 3"), static _ => 0))
            .Throws<InvalidOperationException>();
    }

    // The session admits every statement and only then begins the transaction, which on SQLite waits for the lock of
    // another writer. A statement added meanwhile would be run without being admitted: a table that a database without
    // policies has to refuse.
    [Test]
    public async Task A_batch_that_waits_for_its_transaction_takes_no_statement()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        await using var session = await harness.Factory.OpenSessionAsync();
        await using var writer = new SqliteConnection(harness.ConnectionString);
        await writer.OpenAsync();
        await RunAsync(writer, "BEGIN IMMEDIATE");
        var batch = new StatementBatch();
        batch.AddCount(Note(1, "admitted"));

        var sending = session.ExecuteBatchAsync(batch).AsTask();

        await Assert.That(sending.IsCompleted).IsFalse();

        await Assert
            .That(() => batch.AddCount(OverRefusedTable(Note(2, "slipped in"))))
            .Throws<InvalidOperationException>();

        await RunAsync(writer, "COMMIT");
        await sending;

        await Assert.That(await NotesOfSqliteAsync(writer)).IsEqualTo("admitted");
    }

    // A session over a connection of the application sends the savepoint with the batch, so the provider has taken the
    // statements by the time the application gets a turn; a statement added then is answered by none.
    [Test]
    public async Task A_batch_that_a_call_is_sending_takes_no_statement()
    {
        await using var database = await OutboxDatabase.CreateAsync();
        await using var relay = StallingRelay.To(database.OwnerConnection);
        await using var connection = new NpgsqlConnection(relay.Through(database.OwnerConnection));
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var session = GoodbPostgres.CreateSession(connection, transaction);
        var batch = new StatementBatch();
        batch.AddCount(Journal(1, "admitted"));

        relay.Stall();
        var sending = session.ExecuteBatchAsync(batch).AsTask();

        await Assert.That(sending.IsCompleted).IsFalse();

        await Assert
            .That(() => batch.AddCount(Journal(2, "slipped in")))
            .Throws<InvalidOperationException>();

        relay.Resume();
        await sending;
        await transaction.CommitAsync();

        await Assert.That(await NotesAsync(database)).IsEqualTo("admitted");
    }

    private static PreparedStatement Journal(int id, string note) =>
        new($"INSERT INTO outbox.journal (id, note) VALUES ({id}, '{note}')");

    private static PreparedStatement Note(int number, string text) =>
        new(
            $"""INSERT INTO "batches.note" ("id", "number", "text") VALUES ('{Guid.NewGuid()}', {number}, '{text}')"""
        );

    private static PreparedStatement OverRefusedTable(PreparedStatement statement) =>
        new(statement.Sql)
        {
            PolicedTables =
            [
                new PolicedTable("\"m\".\"e\"", "m.E", "p", true, typeof(object), "c"),
            ],
        };

    private static async Task RunAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<string> NotesOfSqliteAsync(SqliteConnection connection)
    {
        await using var command = connection.CreateCommand();

        command.CommandText =
            """SELECT group_concat("text", ',') FROM (SELECT "text" FROM "batches.note" ORDER BY "number")""";

        return (string)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<string> NotesAsync(OutboxDatabase database)
    {
        await using var connection = new NpgsqlConnection(database.OwnerConnection);
        await connection.OpenAsync();

        await using var command = new NpgsqlCommand(
            "SELECT string_agg(note, ',' ORDER BY id) FROM outbox.journal",
            connection
        );

        return (string)(await command.ExecuteScalarAsync())!;
    }
}
