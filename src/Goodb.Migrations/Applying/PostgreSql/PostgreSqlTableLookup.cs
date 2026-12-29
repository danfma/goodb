using System.Globalization;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Migrations.Changes.PostgreSql;
using Goodb.Migrations.Translation;
using Goodb.Migrations.Translation.PostgreSql;
using Goodb.PostgreSql;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Schema;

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

    // A view or a foreign table may be what an external entity maps, though not what a baseline records.
    private const string Readable =
        "SELECT c.relname::text FROM pg_catalog.pg_class c "
        + OfTable
        + "AND c.relkind IN ('r', 'p', 'f', 'v', 'm')";

    // The type of a domain is the one under it, of the column as of what is declared.
    private const string TypeOfColumn =
        "SELECT pg_catalog.format_type(coalesce(nullif(t.typbasetype, 0), a.atttypid), NULL), "
        + "coalesce((SELECT pg_catalog.format_type(coalesce(nullif(d.typbasetype, 0), d.oid), NULL) "
        + "FROM pg_catalog.pg_type d WHERE d.oid = pg_catalog.to_regtype($4)), $4), "
        + "(a.atthasdef OR a.attidentity <> '' OR t.typdefault IS NOT NULL), "
        + "pg_catalog.format_type(coalesce(nullif(t.typbasetype, 0), a.atttypid), "
        + "CASE WHEN t.typbasetype <> 0 THEN t.typtypmod ELSE a.atttypmod END) "
        + "FROM pg_catalog.pg_attribute a "
        + "JOIN pg_catalog.pg_type t ON t.oid = a.atttypid "
        + "JOIN pg_catalog.pg_class c ON c.oid = a.attrelid "
        + OfTable
        + "AND a.attname = $3::name AND a.attnum > 0 AND NOT a.attisdropped";

    private const string Constraint =
        "SELECT k.conname::text FROM pg_catalog.pg_constraint k "
        + "JOIN pg_catalog.pg_class c ON c.oid = k.conrelid "
        + OfTable
        + "AND k.conname = $3::name";

    private const string ForeignKeyDetails =
        "SELECT k.conname::text, k.confdeltype::text, rn.nspname::text, rc.relname::text, "
        + "(SELECT string_agg(a.attname::text, E'\\x1f' ORDER BY u.ord) "
        + "FROM unnest(k.conkey) WITH ORDINALITY AS u(attnum, ord) "
        + "JOIN pg_catalog.pg_attribute a ON a.attrelid = c.oid AND a.attnum = u.attnum), "
        + "(SELECT string_agg(a.attname::text, E'\\x1f' ORDER BY u.ord) "
        + "FROM unnest(k.confkey) WITH ORDINALITY AS u(attnum, ord) "
        + "JOIN pg_catalog.pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = u.attnum), "
        + "pg_catalog.pg_get_constraintdef(k.oid), current_schema()::text "
        + "FROM pg_catalog.pg_constraint k "
        + "JOIN pg_catalog.pg_class c ON c.oid = k.conrelid "
        + "JOIN pg_catalog.pg_class rc ON rc.oid = k.confrelid "
        + "JOIN pg_catalog.pg_namespace rn ON rn.oid = rc.relnamespace "
        + OfTable
        + "AND k.contype = 'f'";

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

    // With the roles it is for; the role 0 is PUBLIC.
    private const string PermissivePolicy =
        "SELECT '\"' || p.polname::text || '\" for ' || CASE WHEN 0 = ANY (p.polroles) THEN 'PUBLIC' ELSE "
        + "(SELECT string_agg('\"' || pg_catalog.pg_get_userbyid(r)::text || '\"', ', ') "
        + "FROM unnest(p.polroles) AS r) END "
        + "FROM pg_catalog.pg_policy p JOIN pg_catalog.pg_class c ON c.oid = p.polrelid "
        + OfTable
        + "AND p.polpermissive";

    private static readonly string Policy = PolicyNamed(PolicyCatalog.EveryCommand);

    private static readonly string RolePolicy =
        $"{PolicyNamed("$6::text")} AND {PolicyCatalog.IsFor("$5")}";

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

        if (isLive)
        {
            notes.AddRange(
                await ConstraintsLackingAsync(looked, table, cancellationToken)
                    .ConfigureAwait(false)
            );
        }

        return new TableFindings(missing, notes);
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
    public async ValueTask<ForeignKeyFindings> ForeignKeysOfAsync(
        PhysicalTable table,
        CancellationToken cancellationToken
    )
    {
        var looked = new LookedTable(table.Table.Schema ?? string.Empty, table.Table.Name);
        var keys = new List<FoundForeignKey>();
        var currentSchema = string.Empty;

        var rows = session.QueryAsync(
            new AdmittedStatement(Naming(ForeignKeyDetails, [looked.Schema, looked.Name])),
            static reader =>
                (
                    Key: new FoundForeignKey(
                        reader.GetValue<string>(0),
                        new TableRef(reader.GetValue<string>(2), reader.GetValue<string>(3)),
                        PairColumns(reader.GetValue<string>(4), reader.GetValue<string>(5)),
                        DeleteActionFromCode(reader.GetValue<string>(1)),
                        PostgreSqlSetNullColumns.Parse(reader.GetValue<string>(6))
                    ),
                    CurrentSchema: reader.GetValue<string>(7)
                ),
            cancellationToken
        );

        await foreach (var row in rows.ConfigureAwait(false))
        {
            keys.Add(row.Key);
            currentSchema = row.CurrentSchema;
        }

        var dialect = new ForeignKeyDialect(
            StringComparer.Ordinal,
            PostgreSqlRenderer.Instance.QualifyTable,
            expected =>
                string.IsNullOrEmpty(expected.Schema)
                    ? new TableRef(currentSchema, expected.Name)
                    : expected,
            (definition, existing) => ForeignKeyRemedy(table.Table, definition, existing)
        );

        return ForeignKeyAgreement.Compare(table, looked.ToString(), keys, dialect);
    }

    /// <inheritdoc/>
    public async ValueTask<IReadOnlyList<string>> DifferencesOfExternalAsync(
        PhysicalTable table,
        CancellationToken cancellationToken
    )
    {
        var looked = new LookedTable(table.Table.Schema ?? string.Empty, table.Table.Name);

        var found = await FoundAsync(Readable, [looked.Schema, looked.Name], cancellationToken)
            .ConfigureAwait(false);

        if (found.Count == 0)
        {
            return [$"table {looked}, of the external entity {table.Declared.Entity}"];
        }

        var differences = new List<string>();

        foreach (var column in table.Columns.Select(x => x.Definition))
        {
            var difference = await DifferenceOfAsync(looked, column, cancellationToken)
                .ConfigureAwait(false);

            if (difference is not null)
            {
                differences.Add($"{difference} (external entity {table.Declared.Entity})");
            }
        }

        return differences;
    }

    private async ValueTask<string?> DifferenceOfAsync(
        LookedTable table,
        ColumnDef column,
        CancellationToken cancellationToken
    )
    {
        // That of '@postgres::column_type' (044), or that of the values of the member.
        var type = PostgreSqlRenderer.Instance.ColumnTypeName(column);

        var statement = Naming(TypeOfColumn, [table.Schema, table.Name, column.Name, type]);

        var rows = session.QueryAsync(
            new AdmittedStatement(statement),
            static reader => new ColumnType(
                reader.GetValue<string>(0),
                reader.GetValue<string>(1),
                reader.GetValue<bool>(2),
                reader.GetValue<string>(3)
            ),
            cancellationToken
        );

        var name = $"column \"{column.Name}\" of {table}";

        await foreach (var found in rows.ConfigureAwait(false))
        {
            if (!found.Holds(column.ColumnType))
            {
                return $"{name} is {found.Actual}, and the declared type is {found.Declared}";
            }

            if (!found.HoldsSizeOf(column.ColumnType))
            {
                return $"{name} is {found.Sized}, which does not hold every value of {column.ColumnType}, "
                    + "the declared type";
            }

            var isLeftToTheDatabase =
                column.IsGenerated
                || PostgreSqlRenderer.Instance.ColumnDefaultOf(column) is not null;

            return !isLeftToTheDatabase || found.IsFilled
                ? null
                : $"{name} has no default, and the declaration says it has one";
        }

        return name;
    }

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

    private async ValueTask<IReadOnlyList<string>> ConstraintsLackingAsync(
        LookedTable table,
        PhysicalTable expected,
        CancellationToken cancellationToken
    )
    {
        var names = PostgreSqlTranslation
            .Instance.ConstraintsKept(expected)
            .Select(x => x.Name)
            .Concat(expected.ForeignKeys.Select(x => x.Definition.Name));

        var notes = new List<string>();

        foreach (var constraint in names)
        {
            var found = await FoundAsync(
                    Constraint,
                    [table.Schema, table.Name, constraint],
                    cancellationToken
                )
                .ConfigureAwait(false);

            if (found.Count == 0)
            {
                notes.Add($"No constraint of {table} has the name \"{constraint}\".");
            }
        }

        return notes;
    }

    // A policy of another condition, or that Goodb did not write, is not that of the schema; nor is one of a role that
    // is for other roles (065).
    private async ValueTask<IReadOnlyList<string>> PolicyLackingAsync(
        LookedTable table,
        PhysicalTable expected,
        CancellationToken cancellationToken
    )
    {
        var lacking = new List<string>();

        foreach (var policy in expected.Declared.Policies)
        {
            var names = new[]
            {
                table.Schema,
                table.Name,
                policy.Name,
                PostgreSqlRenderer.PolicyComment(policy),
            };

            var found = policy.IsOfRoles
                ? await FoundAsync(
                        RolePolicy,
                        [
                            .. names,
                            TextList.OfInner(policy.Roles.Select(x => x.Value)),
                            PolicyCatalog.CommandOf(policy.Commands()),
                        ],
                        cancellationToken
                    )
                    .ConfigureAwait(false)
                : await FoundAsync(Policy, names, cancellationToken).ConfigureAwait(false);

            if (found.Count == 0)
            {
                lacking.Add(policy.Name);
            }
        }

        return lacking;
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
        "SELECT p.polname::text FROM pg_catalog.pg_policy p "
        + "JOIN pg_catalog.pg_class c ON c.oid = p.polrelid "
        + OfTable
        + "AND p.polname = $3::name AND c.relrowsecurity "
        + $"AND {PolicyCatalog.IsWritten("$4", command)}";

    private async ValueTask<IReadOnlyList<string>> FoundAsync(
        string sql,
        string[] names,
        CancellationToken cancellationToken
    )
    {
        var statement = Naming(sql, names);

        var found = new List<string>();

        var rows = session.QueryAsync(
            new AdmittedStatement(statement),
            static reader => reader.GetValue<string>(0),
            cancellationToken
        );

        await foreach (var row in rows.ConfigureAwait(false))
        {
            found.Add(row);
        }

        return found;
    }

    private static PreparedStatement Naming(string sql, string[] names) =>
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

    private static string ForeignKeyRemedy(
        TableRef table,
        ForeignKeyDef definition,
        FoundForeignKey? existing
    )
    {
        var renderer = PostgreSqlRenderer.Instance;
        var qualified = renderer.QualifyTable(table);
        var added = renderer.ForeignKeyDefinition(definition);

        return existing?.Name is { } name
            ? $"Run: ALTER TABLE {qualified} DROP CONSTRAINT {renderer.Quote(name)}, ADD {added};"
            : $"Run: ALTER TABLE {qualified} ADD {added};";
    }

    private static DatabaseDeleteAction DeleteActionFromCode(string code) =>
        code switch
        {
            "c" => DatabaseDeleteAction.Cascade,
            "n" => DatabaseDeleteAction.SetNull,
            "d" => DatabaseDeleteAction.SetDefault,
            "r" => DatabaseDeleteAction.Restrict,
            _ => DatabaseDeleteAction.NoAction,
        };

    private static IReadOnlyList<ForeignKeyColumn> PairColumns(string local, string referenced)
    {
        var from = local.Split('\x1f');
        var to = referenced.Split('\x1f');

        return [.. from.Zip(to, static (c, r) => new ForeignKeyColumn(c, r))];
    }

    // A text may be held by a column of a limited length too.
    private sealed record ColumnType(string Actual, string Declared, bool IsFilled, string Sized)
    {
        // Whether the column holds what the declared size promises (079). One of no size holds it, as a larger one does.
        public bool HoldsSizeOf(DatabaseColumnType? declared)
        {
            var actual = DatabaseColumnType.From(
                Sized
                    .Replace("character varying", "varchar", StringComparison.Ordinal)
                    .Replace("character(", "char(", StringComparison.Ordinal)
            );

            if (actual is not { } column || declared is not { } type)
            {
                return true;
            }

            if (column.Characters is { } held && type.Characters is { } asked && held < asked)
            {
                return false;
            }

            return type.Digits is not { } wanted
                || column.Digits is not { } has
                || (
                    has.Scale >= wanted.Scale
                    && has.Precision - has.Scale >= wanted.Precision - wanted.Scale
                );
        }

        // A member that names no column type takes 'character varying' for 'text'; one that names it, that type alone.
        // A 'String(n)' is held by a 'text' too, which is larger than it (079).
        public bool Holds(DatabaseColumnType? declared) =>
            declared switch
            {
                null => Actual.Replace("character varying", "text", StringComparison.Ordinal)
                    == Declared,
                { IsOfSize: true, Characters: not null } => Actual is "text" or "character varying",
                _ => Actual == Declared,
            };
    }

    private sealed record LookedTable(string Schema, string Name)
    {
        public override string ToString() => $"\"{Schema}\".\"{Name}\"";
    }
}
