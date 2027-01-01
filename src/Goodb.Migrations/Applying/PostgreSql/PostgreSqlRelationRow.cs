using System.Globalization;
using Goodb.Abstractions.Querying;

namespace Goodb.Migrations.Applying.PostgreSql;

/// <summary>
/// The part of a row of <see cref="PostgreSqlConstraintLookup"/> that says an index of the table, or what else holds the
/// name of a unique constraint that it is to have.
/// </summary>
internal static class PostgreSqlRelationRow
{
    /// <summary>The columns, after those of the constraints. <c>x</c> is the relation, and <c>i</c> its index.</summary>
    public const string Columns =
        "x.oid IS NOT NULL, coalesce(x.relname::text, ''), i.indexrelid IS NOT NULL, "
        + "coalesce(it.relname::text, ''), coalesce(i.indrelid = c.oid, false), "
        + "coalesce((SELECT o.conname::text FROM pg_catalog.pg_constraint o "
        + "WHERE o.conindid = i.indexrelid AND o.contype IN ('p', 'u', 'x') LIMIT 1), ''), "
        + "coalesce(strpos(pg_catalog.pg_get_indexdef(i.indexrelid), ' USING btree (' || p.plain || ')') > 0, false), "
        + "coalesce(it.relkind = 'p' OR x.relispartition, false), "
        + "coalesce(i.indisunique, false), coalesce(am.amname::text, ''), i.indpred IS NOT NULL, "
        // 'indnullsnotdistinct' is new in PostgreSQL 15, so the row is read as JSON.
        + "coalesce((pg_catalog.to_jsonb(i) ->> 'indnullsnotdistinct')::boolean, false), "
        + "coalesce(i.indisvalid, false), coalesce(i.indimmediate, true), "
        + "coalesce(p.names, ''), coalesce(p.expressions, ''), coalesce(p.options, ''), coalesce(p.collations, ''), "
        + "coalesce(p.included, '')";

    /// <summary>
    /// The relations of the tables whose place is in <c>$4</c>: their unique indexes, and what has a name of <c>$3</c>,
    /// each of which is of the table at the same position of <c>$4</c>. The query around it gives <c>t</c>, the place of the
    /// table, <c>n</c>, its schema, and <c>c</c>, the table.
    /// </summary>
    public const string OfTable =
        "SELECT NULL::oid, r.oid FROM ("
        + "SELECT ui.indexrelid FROM pg_catalog.pg_index ui WHERE ui.indrelid = c.oid AND ui.indisunique "
        + "UNION SELECT nc.oid FROM pg_catalog.pg_class nc WHERE nc.relnamespace = n.oid AND nc.relname IN ("
        + "SELECT w.name::name FROM unnest($3::text[], $4::integer[]) AS w(name, ord) WHERE w.ord = t.ord)"
        + ") AS r(oid) WHERE t.ord = ANY($4::integer[])";

    /// <summary>What <see cref="Columns"/> read, of the <c>relation_oid</c> that the query around it has in <c>f</c>.</summary>
    public const string Joins =
        "LEFT JOIN pg_catalog.pg_class x ON x.oid = f.relation_oid "
        + "LEFT JOIN pg_catalog.pg_index i ON i.indexrelid = x.oid "
        + "LEFT JOIN pg_catalog.pg_class it ON it.oid = i.indrelid "
        + "LEFT JOIN pg_catalog.pg_am am ON am.oid = x.relam "
        + "LEFT JOIN LATERAL (SELECT "
        + "string_agg(pg_catalog.quote_ident(a.attname), ', ' ORDER BY e.ord) FILTER (WHERE e.ord <= i.indnkeyatts) AS plain, "
        + "string_agg(coalesce(a.attname::text, ''), E'\\x1f' ORDER BY e.ord) FILTER (WHERE e.ord <= i.indnkeyatts) AS names, "
        + "string_agg(CASE WHEN e.attnum = 0 THEN pg_catalog.pg_get_indexdef(i.indexrelid, e.ord::integer, false) ELSE '' END, "
        + "E'\\x1f' ORDER BY e.ord) FILTER (WHERE e.ord <= i.indnkeyatts) AS expressions, "
        + "string_agg(i.indoption[e.ord - 1]::text, E'\\x1f' ORDER BY e.ord) FILTER (WHERE e.ord <= i.indnkeyatts) AS options, "
        + "string_agg(coalesce((SELECT pg_catalog.quote_ident(l.collname) FROM pg_catalog.pg_collation l "
        + "WHERE l.oid = i.indcollation[e.ord - 1] AND l.oid <> coalesce(a.attcollation, 0::oid)), ''), "
        + "E'\\x1f' ORDER BY e.ord) FILTER (WHERE e.ord <= i.indnkeyatts) AS collations, "
        + "string_agg(a.attname::text, E'\\x1f' ORDER BY e.ord) FILTER (WHERE e.ord > i.indnkeyatts) AS included "
        + "FROM unnest(i.indkey::smallint[]) WITH ORDINALITY AS e(attnum, ord) "
        + "LEFT JOIN pg_catalog.pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = e.attnum AND e.attnum > 0"
        + ") p ON true ";

    private const char Separator = '\x1f';

    /// <summary>The relation of the row, or null in the row of a constraint.</summary>
    /// <param name="reader">The row.</param>
    /// <param name="first">Where <see cref="Columns"/> begin.</param>
    public static FoundNamedRelation? Read(IFieldReader reader, int first)
    {
        if (!reader.GetValue<bool>(first))
        {
            return null;
        }

        var name = reader.GetValue<string>(first + 1);

        if (!reader.GetValue<bool>(first + 2))
        {
            return new FoundNamedRelation(name, Index: null);
        }

        var constraint = reader.GetValue<string>(first + 5);

        return new FoundNamedRelation(name, IndexOf(reader, first + 8))
        {
            Table = reader.GetValue<string>(first + 3),
            IsOnTable = reader.GetValue<bool>(first + 4),
            Constraint = constraint.Length == 0 ? null : constraint,
            HasPlainKey = reader.GetValue<bool>(first + 6),
            IsOfPartitions = reader.GetValue<bool>(first + 7),
        };
    }

    private static FoundIndex IndexOf(IFieldReader reader, int first)
    {
        var names = reader.GetValue<string>(first + 6).Split(Separator);
        var expressions = reader.GetValue<string>(first + 7).Split(Separator);
        var options = reader.GetValue<string>(first + 8).Split(Separator);
        var collations = reader.GetValue<string>(first + 9).Split(Separator);
        var included = reader.GetValue<string>(first + 10);

        return new FoundIndex(
            reader.GetValue<bool>(first),
            reader.GetValue<string>(first + 1),
            [
                .. names.Select(
                    (x, i) =>
                        PostgreSqlKeyColumn.From(
                            x,
                            expressions[i],
                            int.Parse(options[i], CultureInfo.InvariantCulture),
                            collations[i]
                        )
                ),
            ],
            included.Length == 0 ? [] : included.Split(Separator),
            reader.GetValue<bool>(first + 2)
        )
        {
            IsNullsNotDistinct = reader.GetValue<bool>(first + 3),
            IsValid = reader.GetValue<bool>(first + 4),
            IsDeferrable = !reader.GetValue<bool>(first + 5),
        };
    }
}
