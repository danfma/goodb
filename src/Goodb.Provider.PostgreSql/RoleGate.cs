using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.PostgreSql;
using Npgsql;

namespace Goodb.Provider.PostgreSql;

/// <summary>
/// Lets a statement through without the session values of a table only for a role whose own policy needs none (065).
/// The question is one of <see cref="SessionQuestions"/>, asked with every statement and never kept, so that it is about the
/// role that the connection has then.
/// </summary>
/// <param name="tables">The tables whose values the session does not hold.</param>
internal sealed class RoleGate(IReadOnlyList<TableLeftToRole> tables)
{
    private const string Marker = "goodb:left:";

    /// <summary>Puts the question into the batch of the statements.</summary>
    /// <returns>Its command, which the driver completes when the role was let through.</returns>
    public NpgsqlBatchCommand AddTo(NpgsqlBatch batch)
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

    /// <summary>The refusal that a failure of the database is, or null for another failure.</summary>
    public InvalidOperationException? RefusalOf(PostgresException failure)
    {
        for (var i = 0; i < tables.Count; i++)
        {
            if (MarkedCondition.IsFailureOf(failure, MarkerOf(i)))
            {
                return new InvalidOperationException(tables[i].Refusal, failure);
            }
        }

        return null;
    }

    private static string MarkerOf(int table) => $"{Marker}{table}:";

    // A role may not be there, so it is looked for by its name; a role that no policy holds is never let through.
    private static string QuestionOf(int table) =>
        MarkedCondition.Of(
            $"""
            pg_catalog.row_security_active(${(2 * table) + 1}) AND EXISTS (
                SELECT 1 FROM pg_catalog.pg_roles r
                 WHERE r.rolname = ANY ({TextList.Items($"${(2 * table) + 2}")})
                   AND pg_catalog.pg_has_role(r.oid, 'USAGE'))
            """,
            MarkerOf(table)
        );
}
