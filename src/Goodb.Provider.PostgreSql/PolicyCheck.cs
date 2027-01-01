using System.Collections.Concurrent;
using Goodb.Abstractions.Querying;
using Goodb.PostgreSql;
using Npgsql;

namespace Goodb.Provider.PostgreSql;

/// <summary>
/// Asks the database whether its policies hold the role that connects (041), once for each table of a data source that
/// is found to be held: what somebody undoes by hand after that is not seen until the program starts again. What is not
/// held is asked again, so that a repair is seen. Each is asked alone, or as a condition in the batch of the statement
/// (<see cref="PolicyQuestions"/>).
/// </summary>
/// <param name="allowsRoleThatBypasses">Whether a role that no policy holds is let through.</param>
internal sealed class PolicyCheck(bool allowsRoleThatBypasses)
{
    // The option is kept as it was written: true, on, yes or 1.
    private const string ViewQuestion = """
        SELECT c.relkind = 'v' AND COALESCE((
                 SELECT o.option_value::boolean FROM pg_options_to_table(c.reloptions) AS o
                  WHERE o.option_name = 'security_invoker'), false)
          FROM pg_class c
         WHERE c.oid = to_regclass($1)
        """;

    /// <summary>What the marker of each condition begins with.</summary>
    public const string Marker = "goodb:held:";

    // A session over a connection asks for itself, so each text is kept: there are as many as a schema has shapes of
    // statements, and none has a name or a value in it.
    private static readonly ConcurrentDictionary<
        (int RolePolicies, int Position, bool AllowsRoleThatBypasses),
        string
    > TableConditions = new();

    private static readonly ConcurrentDictionary<int, string> ViewConditions = new();

    // By the table as a unit finds it, which is one instance for each build of a schema.
    private readonly ConcurrentDictionary<PolicedTable, bool> _held = new(
        ReferenceEqualityComparer.Instance
    );

    // By the name that the statements have of them.
    private readonly ConcurrentDictionary<string, bool> _heldViews = new(StringComparer.Ordinal);

    public bool IsHeld(PolicedTable table) => _held.ContainsKey(table);

    public bool IsHeld(string view) => _heldViews.ContainsKey(view);

    /// <summary>Keeps that a table, or a view, was found to be held.</summary>
    public void Keep(PolicedTable? table, string? view)
    {
        if (table is not null)
        {
            _held[table] = true;
        }

        if (view is not null)
        {
            _heldViews[view] = true;
        }
    }

    /// <summary>
    /// What <see cref="EnsureHeldAsync"/> finds of a table, as a condition in front of a statement. One that is not there
    /// gives no row, which does not hold.
    /// </summary>
    /// <param name="table">The table.</param>
    /// <param name="position">Its place among what is asked with the statement, which the marker says.</param>
    public NpgsqlBatchCommand ConditionOf(PolicedTable table, int position)
    {
        var command = new NpgsqlBatchCommand(
            TableConditions.GetOrAdd(
                (table.RolePolicies.Count, position, allowsRoleThatBypasses),
                static x => TableConditionOf(x.RolePolicies, x.Position, x.AllowsRoleThatBypasses)
            )
        );

        AddParameters(command.Parameters, table);

        return command;
    }

    /// <summary>What <see cref="EnsureViewsHeldAsync"/> finds of a view, as a condition in front of a statement.</summary>
    /// <param name="view">The view.</param>
    /// <param name="position">Its place among what is asked with the statement, which the marker says.</param>
    public static NpgsqlBatchCommand ConditionOf(string view, int position)
    {
        var command = new NpgsqlBatchCommand(
            ViewConditions.GetOrAdd(
                position,
                static x => "SELECT " + MarkedCondition.Of($"({ViewQuestion})", MarkerOf(x))
            )
        );

        command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = view });

        return command;
    }

    public async ValueTask EnsureHeldAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        IReadOnlyList<PolicedTable> tables,
        CancellationToken cancellationToken
    )
    {
        foreach (var table in tables)
        {
            if (IsHeld(table))
            {
                continue;
            }

            await AskAsync(connection, transaction, table, cancellationToken).ConfigureAwait(false);
            _held[table] = true;
        }
    }

    /// <summary>
    /// Refuses a view over a table with a policy that reads with the rights of its owner (099), which no policy holds:
    /// <c>CREATE OR REPLACE VIEW</c> without the option takes it away and says nothing.
    /// </summary>
    public async ValueTask EnsureViewsHeldAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        IReadOnlyList<string> views,
        CancellationToken cancellationToken
    )
    {
        foreach (var view in views)
        {
            if (IsHeld(view))
            {
                continue;
            }

            await AskViewAsync(connection, transaction, view, cancellationToken)
                .ConfigureAwait(false);

            _heldViews[view] = true;
        }
    }

    private static async ValueTask AskViewAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        string view,
        CancellationToken cancellationToken
    )
    {
        await using var command = new NpgsqlCommand(ViewQuestion, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = view });

        await using var reader = await command
            .ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);

        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException(
                $"The view {view}, which reads a table with a policy, is not in the database."
            );
        }

        if (!reader.GetBoolean(0))
        {
            throw new InvalidOperationException(
                $"The view {view} reads a table with a policy and has no 'security_invoker', so it gives the rows that "
                    + $"its owner may read. Run 'ALTER VIEW {view} SET (security_invoker = true)'."
            );
        }
    }

    private static void AddParameters(NpgsqlParameterCollection parameters, PolicedTable table)
    {
        parameters.Add(new NpgsqlParameter<string> { TypedValue = table.Table });
        parameters.Add(new NpgsqlParameter<string> { TypedValue = table.Policy });
        parameters.Add(new NpgsqlParameter<string> { TypedValue = table.Comment });

        foreach (var policy in table.RolePolicies)
        {
            var texts = new[]
            {
                policy.Name,
                policy.Comment,
                TextList.OfInner(policy.Roles),
                PolicyCatalog.CommandOf(policy.Commands),
            };

            foreach (var text in texts)
            {
                parameters.Add(new NpgsqlParameter<string> { TypedValue = text });
            }
        }
    }

    private async ValueTask AskAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        PolicedTable table,
        CancellationToken cancellationToken
    )
    {
        await using var command = new NpgsqlCommand(
            QuestionOf(table.RolePolicies.Count),
            connection,
            transaction
        );

        AddParameters(command.Parameters, table);

        await using var reader = await command
            .ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);

        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException(
                $"The table {table.Table} of '{table.Entity}', which has a policy, is not in the database."
            );
        }

        // Each of these is in TableConditionOf too, which lets a statement through without a message.
        var role = reader.GetString(0);

        if (!reader.GetBoolean(1) || !reader.GetBoolean(3))
        {
            throw new InvalidOperationException(
                $"The table {table.Table} of '{table.Entity}' does not have row level security with the policy "
                    + $"\"{table.Policy}\". Apply the schema or the migrations that create it; for a "
                    + "table that was there before them, run the statements of the policy that 'goodb migration script' gives, "
                    + "in comments for one that 'adopt' took."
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

        if (!await reader.IsDBNullAsync(6, cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException(
                $"The policy {reader.GetString(6)} of {table.Table} is not the one of this schema: it is missing, "
                    + "or is not permissive, for the command of its 'for:' (every command without one), with the comment "
                    + "of Goodb and for exactly the roles of its 'to:'. A table that exists is not changed by applying the schema: migrate it, or drop "
                    + "the policy and create it again."
            );
        }

        if (!await reader.IsDBNullAsync(4, cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException(
                $"The table {table.Table} of '{table.Entity}' has other permissive policies that apply to the role "
                    + $"'{role}' ({reader.GetString(4)}). PostgreSQL joins them with OR, which would widen the policy "
                    + $"\"{table.Policy}\". Drop them, make them restrictive, or declare the policy of the role with "
                    + $"'postgres::policy(…, to: \"{role}\", name: \"…\")', with 'for:' where it is for one command."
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

    // What AskAsync refuses, each one: a statement runs when this holds.
    private static string TableConditionOf(
        int rolePolicies,
        int position,
        bool allowsRoleThatBypasses
    )
    {
        var isHeld =
            "q.secured AND q.declared AND q.governs AND q.broken IS NULL AND q.others IS NULL"
            + (allowsRoleThatBypasses ? string.Empty : " AND q.active");

        return "SELECT "
            + MarkedCondition.Of(
                $"(SELECT {isHeld} FROM ({QuestionOf(rolePolicies)}) "
                    + "AS q(role, secured, active, declared, others, governs, broken))",
                MarkerOf(position)
            );
    }

    private static string MarkerOf(int position) => $"{Marker}{position}:";

    // row_security_active is false for a superuser, a role with BYPASSRLS and, without FORCE, the owner. Permissive
    // policies are joined with OR, so another one that applies to the role would widen what Goodb's allows.
    // Each name, comment and list of roles is a parameter of its own: a name and a condition are free texts, which no
    // character could divide, and a data source of a caller may send no arrays.
    private static string QuestionOf(int rolePolicies)
    {
        var names = ArrayOf(rolePolicies, first: 4);
        var comments = ArrayOf(rolePolicies, first: 5);
        var roles = ArrayOf(rolePolicies, first: 6);
        var commands = ArrayOf(rolePolicies, first: 7);

        return $"""
        SELECT current_user::text,
               c.relrowsecurity,
               row_security_active(c.oid),
               EXISTS (SELECT 1 FROM pg_policy p WHERE p.polrelid = c.oid AND p.polname = $2),
               (SELECT string_agg(p.polname::text, ', ') FROM pg_policy p
                 WHERE p.polrelid = c.oid AND p.polname <> $2 AND p.polpermissive
                   AND p.polname <> ALL (SELECT d.name::name FROM unnest({names}) AS d(name))
                   AND EXISTS (SELECT 1 FROM unnest(p.polroles) AS r
                                WHERE CASE WHEN r = 0 THEN true ELSE pg_has_role(r, 'MEMBER') END)),
               EXISTS (SELECT 1 FROM pg_policy p
                 WHERE p.polrelid = c.oid AND p.polname = $2 AND {PolicyCatalog.IsWritten("$3", PolicyCatalog.EveryCommand)}
                   AND EXISTS (SELECT 1 FROM unnest(p.polroles) AS r
                                WHERE CASE WHEN r = 0 THEN true ELSE pg_has_role(r, 'USAGE') END)),
               (SELECT string_agg(d.name, ', ')
                  FROM unnest({names}, {comments}, {roles}, {commands}) AS d(name, comment, roles, command)
                 WHERE NOT EXISTS (SELECT 1 FROM pg_policy p
                    WHERE p.polrelid = c.oid AND p.polname = d.name::name AND {PolicyCatalog.IsWritten(
            "d.comment",
            "d.command"
        )}
                      AND {PolicyCatalog.IsFor("d.roles")}))
          FROM pg_class c
         WHERE c.oid = to_regclass($1)
        """;
    }

    // Four parameters for each policy of roles, in the order in which they are added.
    private static string ArrayOf(int rolePolicies, int first) =>
        $"ARRAY[{string.Join(", ", Enumerable.Range(0, rolePolicies).Select(x => $"${(4 * x) + first}"))}]::text[]";
}
