using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.PostgreSql;
using Npgsql;

namespace Goodb.Provider.PostgreSql;

/// <summary>
/// Lets a statement through without the session values of a table only for a role whose own policy needs none (065).
/// The question travels in the batch of the statement, or of the statements that go together (053), in front of them,
/// so that it costs no round trip and is about the role that the connection has then: a role that is not let through
/// fails it, and no statement is run. In a transaction of the application (051) a savepoint stands around the batch,
/// so that the refusal leaves it as it was.
/// </summary>
/// <param name="tables">The tables whose values the session does not hold.</param>
/// <param name="isInCallersTransaction">Whether a transaction of the application holds the connection.</param>
internal sealed class RoleGate(IReadOnlyList<TableLeftToRole> tables, bool isInCallersTransaction)
{
    private const string Marker = "goodb:left:";

    // One name serves: it is made and released in one batch, and a session runs one at a time.
    private const string Savepoint = "goodb_left";

    private const string InvalidText = "22P02";

    /// <summary>The results that the batch gives in front of the statement for the question.</summary>
    public const int Results = 1;

    /// <summary>What goes into the batch before the settings and the statement.</summary>
    public void AddBefore(NpgsqlBatch batch)
    {
        if (isInCallersTransaction)
        {
            batch.BatchCommands.Add(new NpgsqlBatchCommand("SAVEPOINT " + Savepoint));
        }
    }

    /// <summary>The question itself, in front of the statement.</summary>
    /// <returns>Its command, which the driver completes when the role was let through.</returns>
    public NpgsqlBatchCommand AddQuestion(NpgsqlBatch batch)
    {
        var command = new NpgsqlBatchCommand(
            "SELECT " + string.Join(", ", tables.Select((_, i) => QuestionOf(i)))
        );

        foreach (var left in tables)
        {
            command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = left.Table.Table });

            command.Parameters.Add(
                new NpgsqlParameter<string>
                {
                    TypedValue = TextList.Of(left.Table.RolesWithoutValues(left.Command)),
                }
            );
        }

        batch.BatchCommands.Add(command);

        return command;
    }

    /// <summary>What goes into the batch after the statement.</summary>
    public void AddAfter(NpgsqlBatch batch)
    {
        if (isInCallersTransaction)
        {
            batch.BatchCommands.Add(new NpgsqlBatchCommand("RELEASE SAVEPOINT " + Savepoint));
        }
    }

    /// <summary>The refusal that a failure of the database is, or null for another failure.</summary>
    public InvalidOperationException? RefusalOf(PostgresException failure)
    {
        if (failure.SqlState != InvalidText)
        {
            return null;
        }

        for (var i = 0; i < tables.Count; i++)
        {
            if (failure.MessageText.Contains(Marker + i + ":", StringComparison.Ordinal))
            {
                return new InvalidOperationException(tables[i].Refusal, failure);
            }
        }

        return null;
    }

    /// <summary>Puts the transaction back as it was before the refused batch.</summary>
    public async ValueTask UndoAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction)
    {
        if (!isInCallersTransaction)
        {
            return;
        }

        await using var command = new NpgsqlCommand(
            $"ROLLBACK TO SAVEPOINT {Savepoint}; RELEASE SAVEPOINT {Savepoint}",
            connection,
            transaction
        );

        // Not with the token of the call: a transaction left failed would lose what the caller wrote before.
        await command.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
    }

    // A role may not be there, so it is looked for by its name; a role that no policy holds is never let through.
    private static string QuestionOf(int table) =>
        $"""
            CASE WHEN pg_catalog.row_security_active(${(2 * table) + 1}) AND EXISTS (
                SELECT 1 FROM pg_catalog.pg_roles r
                 WHERE r.rolname = ANY ({TextList.Items($"${(2 * table) + 2}")})
                   AND pg_catalog.pg_has_role(r.oid, 'USAGE'))
            THEN true ELSE CAST(pg_catalog.concat('{Marker}{table}:') AS boolean) END
            """;
}
