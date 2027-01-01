using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Providers.ConformanceTests.Schema.Outbox;
using Goodb.Providers.ConformanceTests.Schema.Periods;
using Npgsql;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A batch (053) over a connection of the application with session values (067): they are compared once, before the first
/// statement, and none of the batch runs when they are not those that the application set.
/// </summary>
public sealed class BatchedConnectionValuesConformanceTests
{
    private const string Tenant = "outbox.tenant_id";

    private const string AuditTenant = "outbox.audit_tenant";

    private const string Window = "periods.window";

    private const string Comparison = "pg_catalog.current_setting(";

    private static readonly Guid North = OutboxDatabase.North;

    private static readonly Guid South = OutboxDatabase.South;

    [Test]
    public async Task Values_that_differ_refuse_the_batch_before_any_statement_and_the_transaction_goes_on()
    {
        await using var database = await OutboxDatabase.CreateAsync();
        await CountInsertsAsync(database, "outbox.message");
        await using var connection = await OpenAsync(await database.RoleAsync());

        await using (var transaction = await connection.BeginTransactionAsync())
        {
            await SetTenantAsync(connection, transaction, South);
            await using var session = SessionOf(connection, transaction);

            await Assert
                .That(async () => await session.OutboxAddOwnPair(5, 5))
                .Throws<InvalidOperationException>()
                .WithMessageContaining($"'{Tenant}' is different");

            await Assert.That(await InsertsAsync(database)).IsEqualTo("0");

            await SetTenantAsync(connection, transaction, North);
            await session.OutboxAddOwnPair(6, 6);
            await transaction.CommitAsync();
        }

        await Assert.That(await InsertsAsync(database)).IsEqualTo("1");

        await Assert
            .That(
                await database.RowsAsOwnerAsync(
                    "SELECT id, tenant_id FROM outbox.message WHERE id IN (5, 6) UNION ALL "
                        + "SELECT id, tenant_id FROM outbox.event WHERE id IN (5, 6)"
                )
            )
            .IsEquivalentTo((string[])[$"6 {North}", $"6 {North}"]);
    }

    // The first statement is over a table without a policy, in a unit that reads no value: alone, it is not compared.
    [Test]
    public async Task A_later_statement_that_depends_on_the_values_keeps_the_first_from_running()
    {
        await using var database = await OutboxDatabase.CreateAsync();
        await CountInsertsAsync(database, "outbox.journal");
        await using var connection = await OpenAsync(await database.RoleAsync());
        await using var transaction = await connection.BeginTransactionAsync();
        await using var session = SessionOf(connection, transaction);

        await Assert
            .That(async () => await session.OutboxNoteAndSend(1, "noted"))
            .Throws<InvalidOperationException>()
            .WithMessageContaining($"'{Tenant}' is missing");

        await Assert.That(await InsertsAsync(database)).IsEqualTo("0");

        await session.OutboxAddNote(2, "alone");

        await Assert.That(await InsertsAsync(database)).IsEqualTo("1");
    }

    [Test]
    public async Task The_values_are_compared_once_and_never_written()
    {
        await using var database = await OutboxDatabase.CreateAsync();
        var log = new RecordedLog();
        var builder = new NpgsqlSlimDataSourceBuilder(await database.RoleAsync());
        builder.EnableArrays();
        builder.UseLoggerFactory(log);
        await using var dataSource = builder.Build();
        await using var connection = await dataSource.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await SetTenantAsync(connection, transaction, North);
        await using var session = SessionOf(connection, transaction);
        await session.OutboxAddOwnPair(5, 5);
        log.Clear();

        await session.OutboxAddOwnPair(6, 6);

        // Npgsql says each twice, before and after.
        var sent = log
            .Entries.Where(x =>
                x.Event.Name is "CommandExecutionCompleted" or "BatchExecutionCompleted"
            )
            .Select(x => x.Message)
            .ToList();

        // The comparison and the statements in one batch, and the release of the savepoint of the block.
        await Assert.That(sent.Count(x => x.Contains(Comparison))).IsEqualTo(1);
        await Assert.That(sent.Count(x => x.Contains("INSERT INTO"))).IsEqualTo(1);
        await Assert.That(sent.Any(x => x.Contains("set_config("))).IsFalse();

        await Assert
            .That(sent[0].IndexOf(Comparison, StringComparison.Ordinal))
            .IsLessThan(sent[0].IndexOf("INSERT INTO", StringComparison.Ordinal));
    }

    [Test]
    public async Task A_batch_that_depends_on_no_value_is_not_compared()
    {
        await using var database = await OutboxDatabase.CreateAsync();
        await using var connection = await OpenAsync(await database.RoleAsync());
        await using var transaction = await connection.BeginTransactionAsync();
        await using var session = SessionOf(connection, transaction);
        var batch = new StatementBatch();
        batch.AddCount(new SqlStatement("INSERT INTO outbox.journal VALUES (1, 'one')"));
        batch.AddCount(new SqlStatement("INSERT INTO outbox.journal VALUES (2, 'two')"));

        await Assert.That(async () => await session.ExecuteBatchAsync(batch)).ThrowsNothing();
    }

    // The values are of another module, so the tables are left to the role: both questions have to pass.
    [Test]
    public async Task A_table_left_to_the_role_is_asked_beside_the_values_of_another_module()
    {
        await using var database = await OutboxDatabase.CreateAsync();
        await CountInsertsAsync(database, "outbox.message");

        await using var connection = await OpenAsync(await database.RoleAsync("outbox_dispatcher"));

        await using var transaction = await connection.BeginTransactionAsync();

        await using var session = GoodbPostgres.CreateSession(
            connection,
            transaction,
            new PeriodsSessionValues { Window = "open" }
        );

        // The dispatcher is let through, and the value is not applied.
        await Assert
            .That(async () => await session.OutboxAddTwoMessages(5, 6, North))
            .Throws<InvalidOperationException>()
            .WithMessageContaining($"'{Window}' is missing");

        await SetAsync(connection, transaction, Window, "open");

        // The value is applied, and the second table does not let the dispatcher through.
        await Assert
            .That(async () => await session.OutboxAddPair(5, 5, North))
            .Throws<InvalidOperationException>()
            .WithMessageContaining("'outbox.Event' has a policy");

        await Assert.That(await InsertsAsync(database)).IsEqualTo("0");

        await session.OutboxAddTwoMessages(5, 6, North);
        await transaction.CommitAsync();

        await Assert
            .That(
                await database.RowsAsOwnerAsync(
                    "SELECT id FROM outbox.message WHERE id IN (5, 6) ORDER BY id"
                )
            )
            .IsEquivalentTo((string[])["5", "6"]);
    }

    // Feature 055: the rows of a list are one statement over the policed table, alone and without a batch.
    [Test]
    public async Task Values_that_differ_refuse_a_list_before_any_row()
    {
        await using var database = await OutboxDatabase.CreateAsync();
        await CountInsertsAsync(database, "outbox.message");
        await using var connection = await OpenAsync(await database.RoleAsync());
        await using var transaction = await connection.BeginTransactionAsync();
        await SetTenantAsync(connection, transaction, South);
        await using var session = SessionOf(connection, transaction);
        NewDelivery[] items = [new(5, North, "five"), new(6, North, "six")];

        await Assert
            .That(async () => await session.OutboxAddOwnMessages(items))
            .Throws<InvalidOperationException>()
            .WithMessageContaining($"'{Tenant}' is different");

        await Assert.That(await InsertsAsync(database)).IsEqualTo("0");

        await SetTenantAsync(connection, transaction, North);
        var written = await session.OutboxAddOwnMessages(items);
        await transaction.CommitAsync();

        await Assert.That(written).IsEqualTo(2);

        await Assert
            .That(
                await database.RowsAsOwnerAsync(
                    "SELECT id, tenant_id FROM outbox.message WHERE id IN (5, 6)"
                )
            )
            .IsEquivalentTo((string[])[$"5 {North}", $"6 {North}"]);
    }

    private static ISession SessionOf(NpgsqlConnection connection, NpgsqlTransaction transaction) =>
        GoodbPostgres.CreateSession(connection, transaction, OutboxDatabase.ValuesOf(North));

    private static async Task<NpgsqlConnection> OpenAsync(string connectionString)
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();

        return connection;
    }

    private static async Task SetTenantAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid tenant
    )
    {
        await SetAsync(connection, transaction, Tenant, tenant.ToString());
        await SetAsync(connection, transaction, AuditTenant, tenant.ToString());
    }

    private static async Task SetAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string setting,
        string value
    )
    {
        await using var command = new NpgsqlCommand(
            "SELECT set_config($1, $2, true)",
            connection,
            transaction
        );

        command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = setting });
        command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = value });
        await command.ExecuteNonQueryAsync();
    }

    // A sequence is not rolled back: it tells whether a statement ran, although nothing of it was kept.
    private static Task CountInsertsAsync(OutboxDatabase database, string table) =>
        database.ExecuteAsOwnerAsync(
            $"""
            CREATE SEQUENCE outbox.inserted;
            CREATE FUNCTION outbox.count_insert() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER
                AS 'BEGIN PERFORM nextval(''outbox.inserted''); RETURN NEW; END';
            CREATE TRIGGER count_insert BEFORE INSERT ON {table}
                FOR EACH ROW EXECUTE FUNCTION outbox.count_insert();
            """
        );

    private static async Task<string> InsertsAsync(OutboxDatabase database) =>
        (
            await database.RowsAsOwnerAsync(
                "SELECT CASE WHEN is_called THEN last_value ELSE 0 END FROM outbox.inserted"
            )
        )[0];
}
