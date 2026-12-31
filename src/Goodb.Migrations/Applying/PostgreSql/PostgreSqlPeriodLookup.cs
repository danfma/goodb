using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Schema;
using SqlStatement = Goodb.Abstractions.Querying.SqlStatement;

namespace Goodb.Migrations.Applying.PostgreSql;

/// <summary>
/// Looks in the catalog of PostgreSQL for a rule of periods (108), an exclusion constraint. Its parts are compared in any
/// order, as that changes no row that it refuses.
/// </summary>
internal sealed class PostgreSqlPeriodLookup(IDbSession session, PostgreSqlTableProbe probe)
{
    private const string Method = "gist";
    private const string Equality = "=";
    private const string Overlap = "&&";

    // What PostgreSQL takes for the bounds when they are not written.
    private const string DefaultBounds = ", '[)'::text)";

    // One row for each part, or one for what has the name and is no such constraint, as a constraint has an index of its
    // name.
    private const string Named =
        "SELECT coalesce(t.relname::text, ''), coalesce(t.relname = $3::name, false), "
        + "x.oid IS NOT NULL, coalesce(am.amname::text, ''), coalesce(x.condeferrable, false), "
        + "coalesce(k.ord > i.indnkeyatts, false), coalesce(k.attnum <> 0, false), "
        + "coalesce(CASE WHEN k.attnum <> 0 THEN a.attname::text "
        + "ELSE pg_catalog.pg_get_indexdef(i.indexrelid, k.ord::integer, false) END, ''), "
        + "coalesce((SELECT o.oprname::text FROM pg_catalog.pg_operator o WHERE o.oid = x.conexclop[k.ord]), ''), "
        + "coalesce((SELECT pg_catalog.quote_ident(l.collname) FROM pg_catalog.pg_collation l "
        + "WHERE k.attnum <> 0 AND l.oid = i.indcollation[k.ord - 1] AND l.oid <> a.attcollation), ''), "
        + "i.indpred IS NOT NULL, coalesce(pg_catalog.pg_get_expr(i.indpred, i.indrelid), '') "
        + "FROM pg_catalog.pg_class c "
        + "JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace "
        + "LEFT JOIN pg_catalog.pg_index i ON i.indexrelid = c.oid "
        + "LEFT JOIN pg_catalog.pg_class t ON t.oid = i.indrelid "
        + "LEFT JOIN pg_catalog.pg_am am ON am.oid = c.relam "
        + "LEFT JOIN pg_catalog.pg_constraint x ON x.conindid = c.oid AND x.contype = 'x' "
        + "LEFT JOIN LATERAL pg_catalog.unnest(i.indkey::smallint[]) WITH ORDINALITY AS k(attnum, ord) ON true "
        + "LEFT JOIN pg_catalog.pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum "
        + "AND k.attnum <> 0 "
        + "WHERE n.nspname = coalesce(nullif($1, '')::name, current_schema()) AND c.relname = $2::name "
        + "ORDER BY k.ord";

    private static readonly PostgreSqlRenderer Renderer = PostgreSqlRenderer.Instance;

    public async ValueTask<IndexFindings> LookForAsync(
        TableRef table,
        IndexDef index,
        bool compareCondition,
        CancellationToken cancellationToken
    )
    {
        var quotedTable = Renderer.QualifyTable(table);

        var findings = new IndexFindings(quotedTable, Renderer.Quote(index.Name))
        {
            Kind = SoughtKind.Of(index),
        };

        var parts = await PartsAsync(table, index.Name, cancellationToken).ConfigureAwait(false);

        if (parts.Count == 0)
        {
            return findings with
            {
                IsNameTaken = false,
                Differences = ["there is no such constraint"],
            };
        }

        var differences = Differences(index, parts);

        if (differences.Count > 0)
        {
            return findings with { Differences = differences };
        }

        var key = await new PostgreSqlIndexKey(probe)
            .CompareAsync(
                Renderer.PeriodRange(index.Period!),
                WithoutDefaultBounds(parts.Single(x => !x.IsColumn).Text),
                quotedTable,
                cancellationToken
            )
            .ConfigureAwait(false);

        var condition =
            key.Differences.Count == 0 && compareCondition && index.Condition is { } declared
                ? await new PostgreSqlIndexCondition(probe)
                    .CompareAsync(declared, parts[0].Condition, quotedTable, cancellationToken)
                    .ConfigureAwait(false)
                : null;

        return findings with
        {
            Differences = key.Differences,
            UnreadKey = key.Unread,
            Condition = condition,
        };
    }

    private static IReadOnlyList<string> Differences(IndexDef index, IReadOnlyList<Part> parts)
    {
        var first = parts[0];

        if (!first.IsExclusion)
        {
            return ["what has the name is no exclusion constraint"];
        }

        if (!first.IsOnTable)
        {
            return [$"the constraint of that name is on \"{first.Table}\""];
        }

        return [.. KeyDifferences(index, parts), .. OptionDifferences(index, first)];
    }

    private static IEnumerable<string> KeyDifferences(IndexDef index, IReadOnlyList<Part> parts)
    {
        var key = parts.Where(x => !x.IsIncluded).ToList();
        var alike = ColumnsAlike(index);

        if (!IsKeyOf(key, alike))
        {
            var declared = alike
                .Select(x => $"{Renderer.Quote(x)} WITH {Equality}")
                .Append($"{Renderer.PeriodRange(index.Period!)} WITH {Overlap}");

            yield return $"it is over ({string.Join(", ", key.Select(x => x.Shown))}), and not ({string.Join(", ", declared)})";
        }

        foreach (var part in key.Where(x => x.Collation.Length > 0))
        {
            yield return $"it compares {part.Text} by the collation {part.Collation}, which is not that of the column";
        }

        if (parts.Count > key.Count)
        {
            var included = parts.Where(x => x.IsIncluded).Select(x => x.Text);

            yield return $"it includes ({string.Join(", ", included)})";
        }
    }

    // Each column with '=' and one range with '&&', in any order.
    private static bool IsKeyOf(IReadOnlyList<Part> key, IReadOnlyList<string> alike) =>
        key.Count == alike.Count + 1
        && key.Count(x => x is { IsColumn: false, Operator: Overlap }) == 1
        && key.Where(x => x is { IsColumn: true, Operator: Equality })
            .Select(x => x.Text)
            .ToHashSet(StringComparer.Ordinal)
            .SetEquals(alike);

    private static IReadOnlyList<string> ColumnsAlike(IndexDef index) =>
        [
            .. index
                .Columns.Select(x => x.Column!)
                .Where(x => x != index.Period!.Start && x != index.Period.End)
                .Select(ConstraintNames.AsStored),
        ];

    private static IEnumerable<string> OptionDifferences(IndexDef index, Part first)
    {
        if (first.Method != Method)
        {
            yield return $"its method is {first.Method}, and not {Method}";
        }

        if (first.IsDeferrable)
        {
            yield return "it is deferrable, and the declared one is not";
        }

        if (first.HasCondition && index.Condition is null)
        {
            yield return $"it has the condition {first.Condition}, and the declared one takes every row";
        }

        if (!first.HasCondition && index.Condition is { } declared)
        {
            yield return $"it has no condition, and the declared one has {Renderer.IndexCondition(declared)}";
        }
    }

    private static string WithoutDefaultBounds(string range) =>
        range.EndsWith(DefaultBounds, StringComparison.Ordinal)
            ? range[..^DefaultBounds.Length] + ")"
            : range;

    private async ValueTask<IReadOnlyList<Part>> PartsAsync(
        TableRef table,
        string name,
        CancellationToken cancellationToken
    )
    {
        var statement = new SqlStatement(
            Named,
            writer =>
            {
                writer.Write(1, table.Schema ?? string.Empty);
                writer.Write(2, name);
                writer.Write(3, table.Name);
            }
        );

        var parts = new List<Part>();

        var answer = session.QueryAsync(
            new AdmittedStatement(statement),
            static x => new Part(
                x.GetValue<string>(0),
                x.GetValue<bool>(1),
                x.GetValue<bool>(2),
                x.GetValue<string>(3),
                x.GetValue<bool>(4),
                x.GetValue<bool>(5),
                x.GetValue<bool>(6),
                x.GetValue<string>(7),
                x.GetValue<string>(8),
                x.GetValue<string>(9),
                x.GetValue<bool>(10),
                x.GetValue<string>(11)
            ),
            cancellationToken
        );

        await foreach (var part in answer.ConfigureAwait(false))
        {
            parts.Add(part);
        }

        return parts;
    }

    private sealed record Part(
        string Table,
        bool IsOnTable,
        bool IsExclusion,
        string Method,
        bool IsDeferrable,
        bool IsIncluded,
        bool IsColumn,
        string Text,
        string Operator,
        string Collation,
        bool HasCondition,
        string Condition
    )
    {
        public string Shown => $"{(IsColumn ? Renderer.Quote(Text) : Text)} WITH {Operator}";
    }
}
