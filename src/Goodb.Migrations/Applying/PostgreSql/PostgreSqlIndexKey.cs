using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Applying.PostgreSql;

/// <summary>
/// Compares the calls in the key of an existing index with what PostgreSQL makes of the declared ones over a temporary
/// copy of the table (101): what they are, and the collation that each is ordered by.
/// </summary>
internal sealed class PostgreSqlIndexKey(PostgreSqlTableProbe probe)
{
    private const string ProbeKey =
        "SELECT pg_catalog.pg_get_indexdef(i.indexrelid, 1, false), coalesce(pg_catalog.quote_ident(l.collname), '') "
        + "FROM pg_catalog.pg_index i "
        + "JOIN pg_catalog.pg_class c ON c.oid = i.indexrelid "
        + "LEFT JOIN pg_catalog.pg_collation l ON l.oid = i.indcollation[0] "
        + "WHERE c.relnamespace = pg_catalog.pg_my_temp_schema() AND c.relname = $1::name";

    private static readonly PostgreSqlRenderer Renderer = PostgreSqlRenderer.Instance;

    /// <param name="declared">The key as it is declared, which has as many columns as the one that was found.</param>
    /// <param name="found">The key that the database has.</param>
    /// <param name="quotedTable">The table of the index.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async ValueTask<IndexKeyComparison> CompareAsync(
        IReadOnlyList<IndexColumn> declared,
        IReadOnlyList<KeyColumn> found,
        string quotedTable,
        CancellationToken cancellationToken
    )
    {
        var calls = declared.Zip(found).Where(x => x.First.Expression is not null).ToList();

        if (calls.Count == 0)
        {
            return IndexKeyComparison.Same;
        }

        // Kept outside the reading: a call that cannot be read takes nothing from what those before it say.
        var differences = new List<string>();

        var answer = await probe
            .ReadAsync(
                quotedTable,
                (copy, token) => AddDifferencesAsync(copy, calls, differences, token),
                cancellationToken
            )
            .ConfigureAwait(false);

        return new IndexKeyComparison(differences, answer.Unread);
    }

    /// <summary>Compares the one expression of a rule of periods (108), as the declared one and the found one write it.</summary>
    public async ValueTask<IndexKeyComparison> CompareAsync(
        string declared,
        string found,
        string quotedTable,
        CancellationToken cancellationToken
    )
    {
        var answer = await probe
            .ReadAsync(
                quotedTable,
                async (copy, token) =>
                {
                    var written = await KeyOfAsync(copy, declared, token).ConfigureAwait(false);

                    return written.Sql == found
                        ? IndexKeyComparison.Same
                        : new IndexKeyComparison([IndexKeyComparison.Of(found, written.Sql)], null);
                },
                cancellationToken
            )
            .ConfigureAwait(false);

        return answer.Read ?? new IndexKeyComparison([], answer.Unread);
    }

    private async ValueTask<List<string>> AddDifferencesAsync(
        TableRef copy,
        IReadOnlyList<(IndexColumn Declared, KeyColumn Found)> calls,
        List<string> differences,
        CancellationToken cancellationToken
    )
    {
        foreach (var (declared, found) in calls)
        {
            var written = await KeyOfAsync(copy, Renderer.IndexKey(declared), cancellationToken)
                .ConfigureAwait(false);

            // What PostgreSQL writes may be written otherwise once it has read it again, as that of a condition may.
            var isSame =
                written.Sql == found.Expression
                || (
                    await KeyOfAsync(copy, Joined(written.Sql), cancellationToken)
                        .ConfigureAwait(false)
                ).Sql
                    == (
                        await KeyOfAsync(copy, Joined(found.Expression!), cancellationToken)
                            .ConfigureAwait(false)
                    ).Sql;

            if (!isSame)
            {
                differences.Add(IndexKeyComparison.Of(found.Expression!, written.Sql));
            }
            else if (written.Collation != (found.Collation ?? string.Empty))
            {
                differences.Add(
                    IndexKeyComparison.OfCollation(
                        written.Sql,
                        found.Collation ?? string.Empty,
                        written.Collation
                    )
                );
            }
        }

        return differences;
    }

    private async ValueTask<WrittenKey> KeyOfAsync(
        TableRef copy,
        string expression,
        CancellationToken cancellationToken
    )
    {
        var name = $"goodb_i_{Guid.NewGuid().ToString("N")[..16]}";

        await probe
            .ExecuteAsync(
                $"CREATE INDEX {Renderer.Quote(name)} ON {Renderer.QualifyTable(copy)} (({expression}))",
                cancellationToken
            )
            .ConfigureAwait(false);

        return (
            await probe
                .FirstAsync(
                    ProbeKey,
                    name,
                    static x => new WrittenKey(x.GetValue<string>(0), x.GetValue<string>(1)),
                    cancellationToken
                )
                .ConfigureAwait(false)
        )!;
    }

    private static string Joined(string expression) =>
        CoalesceText.Joined(expression, DatabaseName.PostgreSql);

    private sealed record WrittenKey(string Sql, string Collation);
}
