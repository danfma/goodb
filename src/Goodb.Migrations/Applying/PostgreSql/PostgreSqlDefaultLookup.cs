using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Ir.Dialects;
using SqlStatement = Goodb.Abstractions.Querying.SqlStatement;

namespace Goodb.Migrations.Applying.PostgreSql;

/// <summary>Reads the defaults of the columns of every table in one query, and compares each that is not written alike.</summary>
internal sealed class PostgreSqlDefaultLookup(IDbSession session) : IDefaultLookup
{
    // A domain has a default of its own, which fills a column of it that has none.
    private const string DefaultsOfColumns =
        "SELECT t.ord::integer, "
        + "coalesce(pg_catalog.pg_get_expr(d.adbin, d.adrelid), pg_catalog.pg_get_expr(y.typdefaultbin, 0), y.typdefault, ''), "
        + "a.attgenerated <> '' OR a.attidentity <> '', "
        + "CASE WHEN b.typnamespace = 'pg_catalog'::regnamespace THEN pg_catalog.format_type(b.oid, -1) ELSE '' END "
        + "FROM unnest($1::text[], $2::text[], $3::text[]) WITH ORDINALITY "
        + "AS t(schema_name, table_name, column_name, ord) "
        + "JOIN pg_catalog.pg_namespace n "
        + "ON n.nspname = coalesce(nullif(t.schema_name, '')::name, $4::name) "
        + "JOIN pg_catalog.pg_class c "
        + "ON c.relnamespace = n.oid AND c.relname = t.table_name::name AND c.relkind IN ('r', 'p', 'f') "
        + "JOIN pg_catalog.pg_attribute a "
        + "ON a.attrelid = c.oid AND a.attname = t.column_name::name AND NOT a.attisdropped "
        + "JOIN pg_catalog.pg_type y ON y.oid = a.atttypid "
        // That of a domain over another is not built in, and is compared as it is written.
        + "JOIN pg_catalog.pg_type b ON b.oid = CASE y.typtype WHEN 'd' THEN y.typbasetype ELSE y.oid END "
        + "LEFT JOIN pg_catalog.pg_attrdef d ON d.adrelid = c.oid AND d.adnum = a.attnum "
        + "ORDER BY t.ord";

    private static readonly PostgreSqlRenderer Renderer = PostgreSqlRenderer.Instance;

    private readonly PostgreSqlDefaultComparison _comparison = new(session);

    /// <inheritdoc/>
    public async ValueTask<DefaultReview> ReviewAsync(
        IReadOnlyList<PhysicalTable> tables,
        IReadOnlySet<(string Entity, string Column)> kept,
        CancellationToken cancellationToken
    )
    {
        var expected = ExpectedDefault.Of(tables, kept, Renderer.ColumnDefaultOf);

        if (expected.Count == 0)
        {
            return DefaultReview.Empty;
        }

        var findings = new DefaultFindings();

        foreach (var found in await FoundAsync(expected, cancellationToken).ConfigureAwait(false))
        {
            var declared = expected[found.Ordinal - 1];

            await findings
                .AddAsync(
                    Renderer,
                    declared,
                    found.Default,
                    (table, column) =>
                        $"Run: ALTER TABLE {table} ALTER COLUMN {column} SET DEFAULT {declared.Sql};",
                    () =>
                        _comparison.CompareAsync(
                            declared,
                            found.Default.Sql,
                            found.BuiltInType,
                            cancellationToken
                        )
                )
                .ConfigureAwait(false);
        }

        return findings.Review;
    }

    private async ValueTask<List<FoundColumn>> FoundAsync(
        IReadOnlyList<ExpectedDefault> expected,
        CancellationToken cancellationToken
    )
    {
        var currentSchema = expected.Any(x => string.IsNullOrEmpty(x.Table.Schema))
            ? await CurrentSchemaAsync(cancellationToken).ConfigureAwait(false)
            : string.Empty;

        var schemas = expected.Select(x => x.Table.Schema ?? string.Empty).ToArray();
        var tables = expected.Select(x => x.Table.Name).ToArray();
        var columns = expected.Select(x => x.Column.Name).ToArray();

        var statement = new SqlStatement(
            DefaultsOfColumns,
            writer =>
            {
                writer.WriteArray(1, schemas);
                writer.WriteArray(2, tables);
                writer.WriteArray(3, columns);
                writer.Write(4, currentSchema);
            }
        );

        await session.BeginAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            await session
                .ExecuteAsync(
                    new AdmittedStatement(
                        new SqlStatement(PostgreSqlDefaultComparison.BuiltInSearchPath)
                    ),
                    cancellationToken
                )
                .ConfigureAwait(false);

            var rows = session.QueryAsync(
                new AdmittedStatement(statement),
                static x => new FoundColumn(
                    x.GetValue<int>(0),
                    new FoundDefault(x.GetValue<string>(1), x.GetValue<bool>(2)),
                    x.GetValue<string>(3)
                ),
                cancellationToken
            );

            var found = new List<FoundColumn>();

            await foreach (var row in rows.ConfigureAwait(false))
            {
                found.Add(row);
            }

            return found;
        }
        finally
        {
            await session.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async ValueTask<string> CurrentSchemaAsync(CancellationToken cancellationToken)
    {
        var answer = session.QueryAsync(
            new AdmittedStatement(
                new SqlStatement("SELECT coalesce(pg_catalog.current_schema(), '')")
            ),
            static x => x.GetValue<string>(0),
            cancellationToken
        );

        var schema = string.Empty;

        await foreach (var row in answer.ConfigureAwait(false))
        {
            schema = row;
        }

        return schema;
    }

    // The type is that which a domain is over, without a size, and empty for one that PostgreSQL does not bring.
    private readonly record struct FoundColumn(
        int Ordinal,
        FoundDefault Default,
        string BuiltInType
    );
}
