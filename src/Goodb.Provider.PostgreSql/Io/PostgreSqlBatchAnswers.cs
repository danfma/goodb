using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using Goodb.Abstractions.Providers;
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

        // To the end: what the server still says, up to that of the commit, is where its refusal comes.
        do
        {
            if (StatementOf(reader) is not { ReadsRow: true, IsAnswered: false } statement)
            {
                continue;
            }

            if (statement.ReadsAllRows)
            {
                var count = 0;

                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    if (FailureToRead(statement, fieldReader) is { } readFailure)
                    {
                        await IgnoreRestAsync(reader, cancellationToken).ConfigureAwait(false);
                        readFailure.Throw();
                    }

                    count++;
                }

                statement.Answer(count);

                continue;
            }

            var hasRow = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);

            if (hasRow && FailureToRead(statement, fieldReader) is { } failure)
            {
                await IgnoreRestAsync(reader, cancellationToken).ConfigureAwait(false);
                failure.Throw();
            }

            statement.Answer(hasRow ? 1 : 0);
        } while (await reader.NextResultAsync(cancellationToken).ConfigureAwait(false));

        // One that gives no result set gives no row.
        foreach (var statement in statements.Where(x => x is { ReadsRow: true, IsAnswered: false }))
        {
            statement.Answer(0);
        }
    }

    // The statement whose result set the reader is at. A statement without one is passed over by the driver, and one that
    // is only counted may have one, so its place says nothing. The driver completes a statement when it has read past its
    // last row: a result set without rows is of the last completed one, and one with rows of the one after it.
    private BatchedStatement? StatementOf(NpgsqlDataReader reader)
    {
        var completed = commands.TakeWhile(x => x.StatementType != StatementType.Unknown).Count();
        var index = reader.HasRows ? completed : completed - 1;

        return index >= 0 && index < statements.Count ? statements[index] : null;
    }

    private static ExceptionDispatchInfo? FailureToRead(
        BatchedStatement statement,
        PostgreSqlFieldReader reader
    )
    {
        try
        {
            statement.Read(reader);

            return null;
        }
        catch (Exception failure)
        {
            return ExceptionDispatchInfo.Capture(failure);
        }
    }

    // A row that C# fails to read is the first failure of the batch, and what a later statement fails with, which the
    // disposal of the reader would throw, does not take its place.
    private static async ValueTask IgnoreRestAsync(
        NpgsqlDataReader reader,
        CancellationToken cancellationToken
    )
    {
        try
        {
            while (await reader.NextResultAsync(cancellationToken).ConfigureAwait(false)) { }
        }
        catch (Exception) { }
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
