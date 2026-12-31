using Goodb.Abstractions.Providers;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;

namespace Goodb.Migrations.Applying.Sqlite;

/// <summary>Looks in a SQLite database for the indexes of a replayed schema (063).</summary>
internal sealed class SqliteIndexLookup(IDbSession session) : IIndexLookup
{
    private static readonly SqliteRenderer Renderer = SqliteRenderer.Instance;

    private readonly SqliteCatalog _catalog = new(session);

    public async ValueTask<IndexFindings> LookForAsync(
        TableRef table,
        IndexDef index,
        CancellationToken cancellationToken,
        bool compareCondition = false
    )
    {
        var (tableName, name) = (SqliteRenderer.TableName(table), Renderer.IndexName(table, index));
        var (quotedTable, quoted) = (Renderer.Quote(tableName), Renderer.Quote(name));

        var holders = await _catalog.HoldersOfAsync(name, cancellationToken).ConfigureAwait(false);

        if (holders.Count == 0)
        {
            return IndexFindings.Missing(quotedTable, quoted);
        }

        // A trigger may have the name of an index.
        var holder = holders.FirstOrDefault(x => x.Type == "index") ?? holders[0];

        if (Misplaced(holder, tableName) is { } misplaced)
        {
            return new IndexFindings(quotedTable, quoted) { Differences = [misplaced] };
        }

        var found = await FoundAsync(tableName, name, holder.Sql, cancellationToken)
            .ConfigureAwait(false);

        var structure = IndexAgreement.Differences(
            index,
            found,
            method: null,
            static x => x,
            SqliteNameComparer.Instance,
            Renderer
        );

        var key = structure.Count == 0 ? Compared(index, found) : IndexKeyComparison.Same;

        IReadOnlyList<string> differences = [.. structure, .. key.Differences];

        var condition =
            differences.Count == 0 && compareCondition && index.Condition is { } declared
                ? SqliteIndexCondition.Compare(holder.Sql, Renderer.IndexCondition(declared))
                : null;

        return new IndexFindings(quotedTable, quoted)
        {
            Differences = differences,
            Condition = condition,
            UnreadKey = key.Unread,
        };
    }

    // SQLite keeps what was written, so the expressions are compared by their tokens, a COLLATE among them.
    private static IndexKeyComparison Compared(IndexDef declared, FoundIndex found)
    {
        var differences = new List<string>();

        var expressions = declared
            .Columns.SelectMany(Renderer.IndexKeyParts)
            .Zip(found.Key)
            .Where(x => x.First.Column is null);

        foreach (var (part, actual) in expressions)
        {
            var written = part.Sql;

            if (
                actual.Expression is not { } expression
                || SqliteIndexKey.IsSame(expression, written) is not { } isSame
            )
            {
                return new IndexKeyComparison(differences, "its SQL could not be read.");
            }

            if (!isSame)
            {
                differences.Add(IndexKeyComparison.Of(expression, written));
            }
        }

        return new IndexKeyComparison(differences, null);
    }

    private static string? Misplaced(SqliteHolder holder, string table) =>
        holder.Type != "index" ? $"what has the name is a {holder.Type}"
        : !SqliteNameComparer.Instance.Equals(holder.Table, table)
            ? $"the index of that name is on \"{holder.Table}\""
        : null;

    private async ValueTask<FoundIndex> FoundAsync(
        string table,
        string index,
        string sql,
        CancellationToken cancellationToken
    )
    {
        var listed = await _catalog
            .IndexFactsAsync(table, index, cancellationToken)
            .ConfigureAwait(false);

        var columns = await _catalog
            .IndexColumnsAsync(index, cancellationToken)
            .ConfigureAwait(false);

        var collations = await CollationsAsync(table, cancellationToken).ConfigureAwait(false);
        var written = SqliteIndexKey.Of(sql);

        return new FoundIndex(
            listed.IsUnique,
            Method: null,
            [
                .. columns.Select(
                    (x, i) =>
                        x.Name is { } column
                            ? KeyColumn.From(column, x.IsDescending) with
                            {
                                Collation = OtherThan(collations, column, x.Collation),
                            }
                            : KeyColumn.OfExpression(x.IsDescending) with
                            {
                                Expression = i < written?.Count ? written[i] : null,
                            }
                ),
            ],
            Included: [],
            listed.IsPartial
        );
    }

    // The collation of each column of a table, where its statement says one.
    private async ValueTask<Dictionary<string, string>> CollationsAsync(
        string table,
        CancellationToken cancellationToken
    )
    {
        var sql = await _catalog.TableSqlAsync(table, cancellationToken).ConfigureAwait(false);

        return SqliteTableDefinition
            .Of(sql ?? string.Empty)
            .Columns.Where(x => x.Collation is not null)
            .DistinctBy(x => x.Name, SqliteNameComparer.Instance)
            .ToDictionary(x => x.Name, x => x.Collation!, SqliteNameComparer.Instance);
    }

    // Null when the index orders the column as the column says, which is BINARY unless it says another one.
    private static string? OtherThan(
        Dictionary<string, string> collations,
        string column,
        string collation
    ) =>
        SqliteNameComparer.Instance.Equals(
            collation,
            collations.GetValueOrDefault(column, "BINARY")
        )
            ? null
            : collation;
}
