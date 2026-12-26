using System.Collections.Concurrent;
using Goodb.Abstractions.Querying;
using Goodb.PostgreSql;
using Npgsql;

namespace Goodb.Provider.PostgreSql;

/// <summary>
/// Asks the database whether its policies hold the role that connects (041), once for each table of a data source that
/// is found to be held: what somebody undoes by hand after that is not seen until the program starts again. What is not
/// held is asked again, so that a repair is seen.
/// </summary>
/// <param name="allowsRoleThatBypasses">Whether a role that no policy holds is let through.</param>
internal sealed class PolicyCheck(bool allowsRoleThatBypasses)
{
    // row_security_active is false for a superuser, a role with BYPASSRLS and, without FORCE, the owner. Permissive
    // policies are joined with OR, so another one that applies to the role would widen what Goodb's allows.
    private static readonly string Question = $"""
        SELECT current_user::text,
               c.relrowsecurity,
               row_security_active(c.oid),
               EXISTS (SELECT 1 FROM pg_policy p WHERE p.polrelid = c.oid AND p.polname = $2),
               (SELECT string_agg(p.polname::text, ', ') FROM pg_policy p
                 WHERE p.polrelid = c.oid AND p.polname <> $2 AND p.polpermissive
                   AND EXISTS (SELECT 1 FROM unnest(p.polroles) AS r
                                WHERE CASE WHEN r = 0 THEN true ELSE pg_has_role(r, 'MEMBER') END)),
               EXISTS (SELECT 1 FROM pg_policy p
                 WHERE p.polrelid = c.oid AND p.polname = $2 AND {PolicyCatalog.IsWritten("$3")}
                   AND EXISTS (SELECT 1 FROM unnest(p.polroles) AS r
                                WHERE CASE WHEN r = 0 THEN true ELSE pg_has_role(r, 'USAGE') END))
          FROM pg_class c
         WHERE c.oid = to_regclass($1)
        """;

    private readonly ConcurrentDictionary<(string Table, string Comment), bool> _held = new();

    public async ValueTask EnsureHeldAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        IReadOnlyList<PolicedTable> tables,
        CancellationToken cancellationToken
    )
    {
        foreach (var table in tables)
        {
            if (_held.ContainsKey((table.Table, table.Comment)))
            {
                continue;
            }

            await AskAsync(connection, transaction, table, cancellationToken).ConfigureAwait(false);
            _held[(table.Table, table.Comment)] = true;
        }
    }

    private async ValueTask AskAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        PolicedTable table,
        CancellationToken cancellationToken
    )
    {
        await using var command = new NpgsqlCommand(Question, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = table.Table });
        command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = table.Policy });
        command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = table.Comment });

        await using var reader = await command
            .ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);

        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException(
                $"The table {table.Table} of '{table.Entity}', which has a policy, is not in the database."
            );
        }

        var role = reader.GetString(0);

        if (!reader.GetBoolean(1) || !reader.GetBoolean(3))
        {
            throw new InvalidOperationException(
                $"The table {table.Table} of '{table.Entity}' does not have row level security with the policy "
                    + $"\"{table.Policy}\". Apply the schema or the migrations that create it; for a "
                    + "table that was there before them, run the statements of the policy that 'goodb migration script' gives."
            );
        }

        if (!reader.GetBoolean(5))
        {
            throw new InvalidOperationException(
                $"The policy \"{table.Policy}\" of {table.Table} is not the one of this schema, or does not govern "
                    + $"every statement of the role '{role}'. A table that exists is not changed by applying the "
                    + "schema: migrate it, or drop the policy and create it again."
            );
        }

        if (!await reader.IsDBNullAsync(4, cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException(
                $"The table {table.Table} of '{table.Entity}' has other permissive policies that apply to the role "
                    + $"'{role}' ({reader.GetString(4)}). PostgreSQL joins them with OR, which would widen the policy "
                    + $"\"{table.Policy}\". Drop them, or make them restrictive."
            );
        }

        if (!reader.GetBoolean(2) && !allowsRoleThatBypasses)
        {
            throw new InvalidOperationException(
                $"The role '{role}' is not held by the policy of {table.Table}: a superuser, a role with BYPASSRLS "
                    + "and the owner of a table see every row. Connect with a role of its own, as "
                    + "'CREATE ROLE app LOGIN NOSUPERUSER NOBYPASSRLS' with GRANTs on the schema and its tables. "
                    + "PostgreSqlOptions.DangerouslyAllowRoleThatBypassesPolicies turns this refusal off."
            );
        }
    }
}
