using System.Collections.Generic;
using Goodb.Abstractions.Querying;
using Npgsql;

namespace Goodb.Provider.PostgreSql.Io;

/// <summary>Sends a batch and answers each of its statements with what the server said of it (053).</summary>
/// <param name="batch">The batch.</param>
/// <param name="commands">The commands of the statements, in the batch.</param>
/// <param name="resultsBefore">The results that the batch gives in front of the first statement.</param>
/// <param name="statements">The statements, in the order of their commands.</param>
internal sealed class PostgreSqlBatchAnswers(
    NpgsqlBatch batch,
    IReadOnlyList<NpgsqlBatchCommand> commands,
    int resultsBefore,
    IReadOnlyList<BatchedStatement> statements
)
{
    public async ValueTask ReadAsync(CancellationToken cancellationToken)
    {
        try
        {
            await ReadRowsAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // Also after a failure: what the server ran before it is said of those.
            AnswerCompletedCounts();
        }
    }

    // Each statement that reads a row has a result set; the others have none, and are passed over on the way.
    private async ValueTask ReadRowsAsync(CancellationToken cancellationToken)
    {
        await using var reader = await batch
            .ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);

        for (var i = 0; i < resultsBefore; i++)
        {
            await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
        }

        var fieldReader = new PostgreSqlFieldReader(reader);

        foreach (var statement in statements)
        {
            if (!statement.ReadsRow)
            {
                continue;
            }

            var hasRow = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);

            if (hasRow)
            {
                statement.Read(fieldReader);
            }

            statement.Answer(hasRow ? 1 : 0);
            await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
        }

        // What the server still says, up to that of the commit, is where its refusal comes.
        while (await reader.NextResultAsync(cancellationToken).ConfigureAwait(false)) { }
    }

    // Up to the first statement that the server did not complete, or whose row could not be taken.
    private void AnswerCompletedCounts()
    {
        for (var i = 0; i < statements.Count; i++)
        {
            if (statements[i].IsAnswered)
            {
                continue;
            }

            var command = commands[i];

            if (statements[i].ReadsRow || command.StatementType == StatementType.Unknown)
            {
                return;
            }

            statements[i].Answer((int)command.RecordsAffected);
        }
    }
}
