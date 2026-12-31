using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Schema;
using SqlStatement = Goodb.Abstractions.Querying.SqlStatement;

namespace Goodb.Migrations.Applying.PostgreSql;

/// <summary>Looks in the catalog of PostgreSQL for the indexes of a replayed schema (063).</summary>
internal sealed class PostgreSqlIndexLookup : IIndexLookup
{
    private static readonly PostgreSqlRenderer Renderer = PostgreSqlRenderer.Instance;

    // One row for each column, or one for what has the name and is no index. 'indnullsnotdistinct' is new in
    // PostgreSQL 15, so the row is read as JSON.
    private const string Named =
        "SELECT coalesce(t.relname::text, ''), coalesce(t.relname = $3::name, false), "
        + "coalesce(i.indisunique, false), coalesce(am.amname::text, ''), coalesce(i.indisvalid, false), "
        + "i.indpred IS NOT NULL, coalesce((pg_catalog.to_jsonb(i) ->> 'indnullsnotdistinct')::boolean, false), "
        + "coalesce(k.ord <= i.indnkeyatts, false), coalesce(a.attname::text, ''), "
        + "coalesce(i.indoption[k.ord - 1]::integer, 0), "
        + "coalesce(pg_catalog.pg_get_expr(i.indpred, i.indrelid), ''), "
        // The text of an expression, and the collation of one, or of a column that has another one by itself (101).
        + "CASE WHEN k.attnum = 0 THEN pg_catalog.pg_get_indexdef(i.indexrelid, k.ord::integer, false) ELSE '' END, "
        + "coalesce((SELECT pg_catalog.quote_ident(l.collname) FROM pg_catalog.pg_collation l "
        + "WHERE l.oid = i.indcollation[k.ord - 1] AND l.oid <> coalesce(a.attcollation, 0::oid)), ''), "
        // False for the index of a DEFERRABLE constraint, whatever its INITIALLY says.
        + "coalesce(i.indimmediate, true) "
        + "FROM pg_catalog.pg_class c "
        + "JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace "
        + "LEFT JOIN pg_catalog.pg_index i ON i.indexrelid = c.oid "
        + "LEFT JOIN pg_catalog.pg_class t ON t.oid = i.indrelid "
        + "LEFT JOIN pg_catalog.pg_am am ON am.oid = c.relam "
        + "LEFT JOIN LATERAL pg_catalog.unnest(i.indkey::smallint[]) WITH ORDINALITY AS k(attnum, ord) ON true "
        + "LEFT JOIN pg_catalog.pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum "
        + "AND k.attnum > 0 "
        + "WHERE n.nspname = coalesce(nullif($1, '')::name, current_schema()) AND c.relname = $2::name "
        + "ORDER BY k.ord";

    // The bits of 'indoption'.
    private const int Descending = 1;

    private const int NullsFirst = 2;

    private readonly IDbSession _session;
    private readonly PostgreSqlTableProbe _probe;
    private readonly PostgreSqlPeriodLookup _periods;

    public PostgreSqlIndexLookup(IDbSession session)
    {
        _session = session;
        _probe = new PostgreSqlTableProbe(session);
        _periods = new PostgreSqlPeriodLookup(session, _probe);
    }

    public async ValueTask<IndexFindings> LookForAsync(
        TableRef table,
        IndexDef index,
        CancellationToken cancellationToken,
        bool compareCondition = false
    )
    {
        if (index.Period is not null)
        {
            return await _periods
                .LookForAsync(table, index, compareCondition, cancellationToken)
                .ConfigureAwait(false);
        }

        var schema = table.Schema ?? string.Empty;
        var (quotedTable, quoted) = (Renderer.QualifyTable(table), Renderer.Quote(index.Name));

        var rows = await RowsAsync([schema, index.Name, table.Name], cancellationToken)
            .ConfigureAwait(false);

        if (rows.Count == 0)
        {
            return IndexFindings.Missing(quotedTable, quoted);
        }

        var first = rows[0];

        IReadOnlyList<string> structure =
            first.Table.Length == 0 ? ["what has the name is no index"]
            : !first.IsOnTable ? [$"the index of that name is on \"{first.Table}\""]
            : IndexAgreement.Differences(
                index,
                FoundOf(rows),
                index.Method?.Value ?? "btree",
                ConstraintNames.AsStored,
                StringComparer.Ordinal,
                Renderer
            );

        var key =
            structure.Count == 0
                ? await new PostgreSqlIndexKey(_probe)
                    .CompareAsync(
                        index.Columns,
                        [.. rows.Where(x => x.IsOfKey).Select(KeyColumnOf)],
                        quotedTable,
                        cancellationToken
                    )
                    .ConfigureAwait(false)
                : IndexKeyComparison.Same;

        IReadOnlyList<string> differences = [.. structure, .. key.Differences];

        var condition =
            differences.Count == 0 && compareCondition && index.Condition is not null
                ? await new PostgreSqlIndexCondition(_probe)
                    .CompareAsync(index.Condition, first.Condition, quotedTable, cancellationToken)
                    .ConfigureAwait(false)
                : null;

        return new IndexFindings(quotedTable, quoted)
        {
            Differences = differences,
            Condition = condition,
            UnreadKey = key.Unread,
        };
    }

    private async ValueTask<IReadOnlyList<IndexRow>> RowsAsync(
        string[] names,
        CancellationToken cancellationToken
    )
    {
        var statement = new SqlStatement(
            Named,
            writer =>
            {
                for (var i = 0; i < names.Length; i++)
                {
                    writer.Write(i + 1, names[i]);
                }
            }
        );

        var rows = new List<IndexRow>();

        var answer = _session.QueryAsync(
            new AdmittedStatement(statement),
            static x => new IndexRow(
                x.GetValue<string>(0),
                x.GetValue<bool>(1),
                x.GetValue<bool>(2),
                x.GetValue<string>(3),
                x.GetValue<bool>(4),
                x.GetValue<bool>(5),
                x.GetValue<bool>(6),
                x.GetValue<bool>(7),
                x.GetValue<string>(8),
                x.GetValue<int>(9),
                x.GetValue<string>(10),
                x.GetValue<string>(11),
                x.GetValue<string>(12),
                x.GetValue<bool>(13)
            ),
            cancellationToken
        );

        await foreach (var row in answer.ConfigureAwait(false))
        {
            rows.Add(row);
        }

        return rows;
    }

    private static FoundIndex FoundOf(IReadOnlyList<IndexRow> rows)
    {
        var first = rows[0];

        return new FoundIndex(
            first.IsUnique,
            first.Method,
            [.. rows.Where(x => x.IsOfKey).Select(KeyColumnOf)],
            [.. rows.Where(x => !x.IsOfKey).Select(x => x.Column)],
            first.HasCondition
        )
        {
            IsNullsNotDistinct = first.IsNullsNotDistinct,
            IsValid = first.IsValid,
            IsDeferrable = !first.IsImmediate,
        };
    }

    // PostgreSQL puts NULL last going up and first going down, which is said of neither side.
    private static KeyColumn KeyColumnOf(IndexRow row)
    {
        var isDescending = (row.Option & Descending) != 0;
        var isNullsFirst = (row.Option & NullsFirst) != 0;

        var said = isNullsFirst == isDescending ? default(bool?) : isNullsFirst;

        var collation = row.Collation.Length == 0 ? null : row.Collation;

        return row.Column.Length == 0
            ? KeyColumn.OfExpression(isDescending, said) with
            {
                Expression = row.Expression,
                Collation = collation,
            }
            : KeyColumn.From(row.Column, isDescending, said) with
            {
                Collation = collation,
            };
    }

    private sealed record IndexRow(
        string Table,
        bool IsOnTable,
        bool IsUnique,
        string Method,
        bool IsValid,
        bool HasCondition,
        bool IsNullsNotDistinct,
        bool IsOfKey,
        string Column,
        int Option,
        string Condition,
        string Expression,
        string Collation,
        bool IsImmediate
    );
}
