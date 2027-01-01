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
        + "coalesce(pg_catalog.pg_get_expr(d.adbin, d.adrelid), y.typdefault, ''), "
        + "a.attgenerated <> '' OR a.attidentity <> '', "
        + "pg_catalog.format_type(a.atttypid, a.atttypmod) "
        + "FROM unnest($1::text[], $2::text[], $3::text[]) WITH ORDINALITY "
        + "AS t(schema_name, table_name, column_name, ord) "
        + "JOIN pg_catalog.pg_namespace n "
        + "ON n.nspname = coalesce(nullif(t.schema_name, '')::name, current_schema()) "
        + "JOIN pg_catalog.pg_class c "
        + "ON c.relnamespace = n.oid AND c.relname = t.table_name::name AND c.relkind IN ('r', 'p', 'f') "
        + "JOIN pg_catalog.pg_attribute a "
        + "ON a.attrelid = c.oid AND a.attname = t.column_name::name AND NOT a.attisdropped "
        + "JOIN pg_catalog.pg_type y ON y.oid = a.atttypid "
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

        var differing = new List<string>();
        var warnings = new List<string>();

        foreach (var found in await FoundAsync(expected, cancellationToken).ConfigureAwait(false))
        {
            var declared = expected[found.Ordinal - 1];
            var table = Renderer.QualifyTable(declared.Table);
            var column = Renderer.Quote(declared.Column.Name);

            var remedy =
                $"Run: ALTER TABLE {table} ALTER COLUMN {column} SET DEFAULT {declared.Sql};";

            if (found.IsComputed)
            {
                differing.Add(DefaultFindings.Computed(table, column, declared.Sql));

                continue;
            }

            if (found.Sql.Length == 0)
            {
                differing.Add(DefaultFindings.Missing(table, column, declared.Sql, remedy));

                continue;
            }

            var comparison = await _comparison
                .CompareAsync(declared, found.Sql, found.Type, cancellationToken)
                .ConfigureAwait(false);

            if (comparison.Unread is { } why)
            {
                warnings.Add(DefaultFindings.NotCompared(table, column, why));
            }
            else if (!comparison.IsSame)
            {
                differing.Add(
                    DefaultFindings.Another(table, column, found.Sql, declared.Sql, remedy)
                );
            }
        }

        return new DefaultReview(differing, warnings);
    }

    private async ValueTask<List<FoundDefault>> FoundAsync(
        IReadOnlyList<ExpectedDefault> expected,
        CancellationToken cancellationToken
    )
    {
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
            }
        );

        var rows = session.QueryAsync(
            new AdmittedStatement(statement),
            static x => new FoundDefault(
                x.GetValue<int>(0),
                x.GetValue<string>(1),
                x.GetValue<bool>(2),
                x.GetValue<string>(3)
            ),
            cancellationToken
        );

        var found = new List<FoundDefault>();

        await foreach (var row in rows.ConfigureAwait(false))
        {
            found.Add(row);
        }

        return found;
    }

    // What a column has; its text is empty for none.
    private readonly record struct FoundDefault(
        int Ordinal,
        string Sql,
        bool IsComputed,
        string Type
    );
}
