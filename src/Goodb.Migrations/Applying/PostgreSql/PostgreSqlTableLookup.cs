using System.Globalization;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Migrations.Changes.PostgreSql;
using Goodb.Migrations.Translation;
using Goodb.PostgreSql;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Schema;
using SqlStatement = Goodb.Abstractions.Querying.SqlStatement;

namespace Goodb.Migrations.Applying.PostgreSql;

/// <summary>
/// Looks in a PostgreSQL database for the tables of a replayed schema (031, "baseline"). Names are compared exactly, as
/// the generated SQL quotes them, and cut to 63 bytes, as PostgreSQL cuts them. Types are not compared.
/// </summary>
internal sealed class PostgreSqlTableLookup(IDbSession session) : ITableLookup
{
    private const string OfTable =
        "JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace "
        + "WHERE n.nspname = coalesce(nullif($1, '')::name, current_schema()) AND c.relname = $2::name ";

    private const string Table =
        "SELECT c.relname::text FROM pg_catalog.pg_class c "
        + OfTable
        + "AND c.relkind IN ('r', 'p', 'f')";

    private const string Column =
        "SELECT a.attname::text FROM pg_catalog.pg_attribute a "
        + "JOIN pg_catalog.pg_class c ON c.oid = a.attrelid "
        + OfTable
        + "AND a.attname = $3::name AND a.attnum > 0 AND NOT a.attisdropped";

    // One row for each of the named columns that is there, and one empty name when none is: no row says that the table
    // is not. The declared name is what comes back, and PostgreSQL cuts it to compare it, as in 'Column'. Each row also
    // says whether the table has row level security (#465). The policies are not read here, as this runs for every table.
    private const string ColumnsOfTable =
        "SELECT coalesce(found.name, ''), c.relrowsecurity FROM pg_catalog.pg_class c "
        + "LEFT JOIN LATERAL (SELECT declared.name "
        + "FROM pg_catalog.unnest($3::text[]) AS declared(name) "
        + "JOIN pg_catalog.pg_attribute a ON a.attname = declared.name::name "
        + "WHERE a.attrelid = c.oid AND a.attnum > 0 AND NOT a.attisdropped) found ON true "
        + OfTable
        + "AND c.relkind IN ('r', 'p', 'f')";

    private const string ForeignKeyOver =
        "SELECT k.conname::text FROM pg_catalog.pg_constraint k "
        + "JOIN pg_catalog.pg_class c ON c.oid = k.conrelid "
        + "JOIN pg_catalog.pg_attribute a ON a.attrelid = c.oid AND a.attnum = ANY (k.conkey) "
        + OfTable
        + "AND k.contype = 'f' AND a.attname = $3::name";

    private const string TableForce =
        "SELECT c.relforcerowsecurity::text FROM pg_catalog.pg_class c "
        + OfTable
        + "AND c.relkind IN ('r', 'p', 'f')";

    private const string AnyPolicy =
        "SELECT p.polname::text FROM pg_catalog.pg_policy p "
        + "JOIN pg_catalog.pg_class c ON c.oid = p.polrelid "
        + OfTable
        + "LIMIT 1";

    // With the roles it is for; the role 0 is PUBLIC.
    private const string PermissivePolicy =
        "SELECT '\"' || p.polname::text || '\" for ' || CASE WHEN 0 = ANY (p.polroles) THEN 'PUBLIC' ELSE "
        + "(SELECT string_agg('\"' || pg_catalog.pg_get_userbyid(r)::text || '\"', ', ') "
        + "FROM unnest(p.polroles) AS r) END "
        + "FROM pg_catalog.pg_policy p JOIN pg_catalog.pg_class c ON c.oid = p.polrelid "
        + OfTable
        + "AND p.polpermissive";

    // One without the comment that is for a role alone is another policy, which no comment makes the one of the schema.
    private static readonly string Policy =
        $"{PolicyNamed(PolicyCatalog.EveryCommand)} AND (0 = ANY (p.polroles) "
        + $"OR starts_with({PolicyCatalog.Comment}, '{PostgreSqlRenderer.PolicyCommentStart}'))";

    private static readonly string RolePolicy =
        $"{PolicyNamed("$5::text")} AND {PolicyCatalog.IsFor("$4")}";

    private readonly PostgreSqlComputedColumnLookup _computed = new(session);

    /// <inheritdoc/>
    public async ValueTask<TableFindings> LookForAsync(
        PhysicalTable table,
        bool isLive,
        IReadOnlySet<string> keptColumns,
        CancellationToken cancellationToken
    )
    {
        var looked = new LookedTable(table.Table.Schema ?? string.Empty, table.Table.Name);

        if (!await IsThereAsync(looked, cancellationToken).ConfigureAwait(false))
        {
            return isLive
                ? new TableFindings([$"table {looked}"], [])
                : new TableFindings([], [$"The kept table {looked} is not there."]);
        }

        var missing = new List<string>();
        var notes = new List<string>();

        foreach (var (_, column, _) in table.Columns)
        {
            var isKept = !isLive || keptColumns.Contains(column.Name);

            var isThere = await HasColumnAsync(looked, column.Name, cancellationToken)
                .ConfigureAwait(false);

            if (!isThere && isKept)
            {
                notes.Add($"The kept column \"{column.Name}\" of {looked} is not there.");
            }
            else if (!isThere)
            {
                missing.Add($"column \"{column.Name}\" of {looked}");
            }
            else if (isKept)
            {
                notes.AddRange(
                    await ForeignKeysLeftAsync(looked, column.Name, cancellationToken)
                        .ConfigureAwait(false)
                );
            }
        }

        return new TableFindings(missing, notes);
    }

    /// <inheritdoc/>
    public async ValueTask<FoundColumns> ColumnsThereAsync(
        PhysicalTable table,
        CancellationToken cancellationToken
    )
    {
        var looked = new LookedTable(table.Table.Schema ?? string.Empty, table.Table.Name);
        var columns = table.Columns.Select(x => x.Definition.Name).ToArray();

        var statement = new SqlStatement(
            ColumnsOfTable,
            writer =>
            {
                writer.Write(1, looked.Schema);
                writer.Write(2, looked.Name);
                writer.WriteArray(3, columns);
            }
        );

        var found = await FoundAsync(
                statement,
                static reader =>
                    (Column: reader.GetValue<string>(0), HasRowSecurity: reader.GetValue<bool>(1)),
                cancellationToken
            )
            .ConfigureAwait(false);

        return new FoundColumns(
            looked.ToString(),
            found.Count == 0
                ? null
                : found
                    .Select(x => x.Column)
                    .Where(x => x.Length > 0)
                    .ToHashSet(StringComparer.Ordinal)
        )
        {
            HasRowSecurity = found.Any(x => x.HasRowSecurity),
        };
    }

    /// <inheritdoc/>
    public ValueTask<ComputedColumnFindings> ComputedColumnAsync(
        TableRef table,
        ColumnDef column,
        CancellationToken cancellationToken
    ) => _computed.LookForAsync(table, column, cancellationToken);

    /// <inheritdoc/>
    public async ValueTask<bool> HasPolicyAsync(
        PhysicalTable table,
        CancellationToken cancellationToken
    )
    {
        var found = await FoundAsync(
                AnyPolicy,
                [table.Table.Schema ?? string.Empty, table.Table.Name],
                cancellationToken
            )
            .ConfigureAwait(false);

        return found.Count > 0;
    }

    /// <inheritdoc/>
    public async ValueTask<PolicyFindings> PoliciesOfAsync(
        PhysicalTable table,
        CancellationToken cancellationToken
    )
    {
        var looked = new LookedTable(table.Table.Schema ?? string.Empty, table.Table.Name);
        var expectedForce = table.Declared.Policies.Any(x => x.IsForced);
        var forced = await IsForcedAsync(looked, cancellationToken).ConfigureAwait(false);

        return new PolicyFindings(looked.ToString())
        {
            Lacking = await PolicyLackingAsync(looked, table, cancellationToken)
                .ConfigureAwait(false),
            Others = await OtherPoliciesAsync(looked, table, cancellationToken)
                .ConfigureAwait(false),
            LacksForce = expectedForce && forced == false,
            UnexpectedForce = !expectedForce && forced == true,
        };
    }

    /// <inheritdoc/>
    public ValueTask<IReadOnlyList<string>> DifferencesOfExternalAsync(
        AskedExternal external,
        CancellationToken cancellationToken
    ) => FoundAsync(new SqlStatement(PostgreSqlExternalQuestion.Of(external)), cancellationToken);

    private async ValueTask<bool?> IsForcedAsync(
        LookedTable table,
        CancellationToken cancellationToken
    )
    {
        var found = await FoundAsync(TableForce, [table.Schema, table.Name], cancellationToken)
            .ConfigureAwait(false);

        return found.Count == 0 ? null : found[0] == "true";
    }

    private async ValueTask<bool> IsThereAsync(
        LookedTable table,
        CancellationToken cancellationToken
    )
    {
        var found = await FoundAsync(Table, [table.Schema, table.Name], cancellationToken)
            .ConfigureAwait(false);

        return found.Count > 0;
    }

    private async ValueTask<bool> HasColumnAsync(
        LookedTable table,
        string column,
        CancellationToken cancellationToken
    )
    {
        var found = await FoundAsync(Column, [table.Schema, table.Name, column], cancellationToken)
            .ConfigureAwait(false);

        return found.Count > 0;
    }

    // Those that a kept column still has, which nothing removes by itself.
    private async ValueTask<IEnumerable<string>> ForeignKeysLeftAsync(
        LookedTable table,
        string column,
        CancellationToken cancellationToken
    )
    {
        var keys = await FoundAsync(
                ForeignKeyOver,
                [table.Schema, table.Name, column],
                cancellationToken
            )
            .ConfigureAwait(false);

        return keys.Select(x =>
            $"The foreign key \"{x}\" is still on the kept column \"{column}\" of {table}: "
            + $"nothing removes it but 'remove constraint \"{x}\"' in a new migration."
        );
    }

    // A policy of another condition, or that Goodb did not write, is not that of the schema; nor is one of a role that
    // is for other roles (065).
    private async ValueTask<IReadOnlyList<LackingPolicy>> PolicyLackingAsync(
        LookedTable table,
        PhysicalTable expected,
        CancellationToken cancellationToken
    )
    {
        var lacking = new List<LackingPolicy>();

        foreach (var policy in expected.Declared.Policies)
        {
            var found = await CommentsOfAsync(table, policy, cancellationToken)
                .ConfigureAwait(false);

            if (found.Contains(PostgreSqlRenderer.PolicyComment(policy)))
            {
                continue;
            }

            // A comment of Goodb with another condition says that the policy is another one.
            var lacksCommentAlone = found.Any(x =>
                !x.StartsWith(PostgreSqlRenderer.PolicyCommentStart, StringComparison.Ordinal)
            );

            lacking.Add(
                new LackingPolicy(policy.Name)
                {
                    CommentToWrite = lacksCommentAlone
                        ? PostgreSqlRenderer.Instance.CommentOnPolicy(expected.Table, policy)
                        : null,
                }
            );
        }

        return lacking;
    }

    // The comment of the policy of that name, empty where it has none, if it is permissive and for the same command and roles.
    private ValueTask<IReadOnlyList<string>> CommentsOfAsync(
        LookedTable table,
        PolicyDef policy,
        CancellationToken cancellationToken
    )
    {
        var names = new[] { table.Schema, table.Name, policy.Name };

        return policy.IsOfRoles
            ? FoundAsync(
                RolePolicy,
                [
                    .. names,
                    TextList.OfInner(policy.Roles.Select(x => x.Value)),
                    PolicyCatalog.CommandOf(policy.Commands()),
                ],
                cancellationToken
            )
            : FoundAsync(Policy, names, cancellationToken);
    }

    // One with the name of a policy of the schema is that policy, or keeps it from being there.
    private async ValueTask<IReadOnlyList<string>> OtherPoliciesAsync(
        LookedTable table,
        PhysicalTable expected,
        CancellationToken cancellationToken
    )
    {
        var declared = expected.Declared.Policies.Select(x => x.Name).ToArray();

        var names = string.Join(
            ", ",
            declared.Select(
                (_, i) => string.Create(CultureInfo.InvariantCulture, $"${i + 3}::name")
            )
        );

        return await FoundAsync(
                $"{PermissivePolicy} AND p.polname NOT IN ({names}) ORDER BY p.polname",
                [table.Schema, table.Name, .. declared],
                cancellationToken
            )
            .ConfigureAwait(false);
    }

    private static string PolicyNamed(string command) =>
        $"SELECT coalesce({PolicyCatalog.Comment}, '') FROM pg_catalog.pg_policy p "
        + "JOIN pg_catalog.pg_class c ON c.oid = p.polrelid "
        + OfTable
        + "AND p.polname = $3::name AND c.relrowsecurity "
        + $"AND {PolicyCatalog.IsShaped(command)}";

    private ValueTask<IReadOnlyList<string>> FoundAsync(
        string sql,
        string[] names,
        CancellationToken cancellationToken
    ) => FoundAsync(Naming(sql, names), cancellationToken);

    private ValueTask<IReadOnlyList<string>> FoundAsync(
        SqlStatement statement,
        CancellationToken cancellationToken
    ) => FoundAsync(statement, static reader => reader.GetValue<string>(0), cancellationToken);

    private async ValueTask<IReadOnlyList<TRow>> FoundAsync<TRow>(
        SqlStatement statement,
        RowMaterializer<TRow> read,
        CancellationToken cancellationToken
    )
    {
        var found = new List<TRow>();

        var rows = session.QueryAsync(new AdmittedStatement(statement), read, cancellationToken);

        await foreach (var row in rows.ConfigureAwait(false))
        {
            found.Add(row);
        }

        return found;
    }

    private static SqlStatement Naming(string sql, string[] names) =>
        new(
            sql,
            writer =>
            {
                for (var i = 0; i < names.Length; i++)
                {
                    writer.Write(i + 1, names[i]);
                }
            }
        );

    private sealed record LookedTable(string Schema, string Name)
    {
        public override string ToString() => $"\"{Schema}\".\"{Name}\"";
    }
}
