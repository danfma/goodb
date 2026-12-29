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

        IReadOnlyList<string> differences =
            holder.Type != "index" ? [$"what has the name is a {holder.Type}"]
            : !SqliteNameComparer.Instance.Equals(holder.Table, tableName)
                ? [$"the index of that name is on \"{holder.Table}\""]
            : IndexAgreement.Differences(
                index,
                await FoundAsync(tableName, name, cancellationToken).ConfigureAwait(false),
                method: null,
                static x => x,
                SqliteNameComparer.Instance
            );

        var conditionWarning =
            differences.Count == 0 && compareCondition && index.Condition is { } condition
                ? SqliteIndexCondition.Warning(
                    holder.Sql,
                    Renderer.IndexCondition(condition),
                    quotedTable,
                    quoted
                )
                : null;

        return new IndexFindings(quotedTable, quoted)
        {
            Differences = differences,
            ConditionWarning = conditionWarning,
        };
    }

    private async ValueTask<FoundIndex> FoundAsync(
        string table,
        string index,
        CancellationToken cancellationToken
    )
    {
        var listed = await _catalog
            .IndexFactsAsync(table, index, cancellationToken)
            .ConfigureAwait(false);

        var columns = await _catalog
            .IndexColumnsAsync(index, cancellationToken)
            .ConfigureAwait(false);

        return new FoundIndex(
            listed.IsUnique,
            Method: null,
            [
                .. columns.Select(x =>
                    x.Name is { } column
                        ? KeyColumn.From(column, x.IsDescending)
                        : KeyColumn.OfExpression(x.IsDescending)
                ),
            ],
            Included: [],
            listed.IsPartial
        );
    }
}
