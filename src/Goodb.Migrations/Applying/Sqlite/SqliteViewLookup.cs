using Goodb.Abstractions.Providers;
using Goodb.Migrations.Translation.Sqlite;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Views;

namespace Goodb.Migrations.Applying.Sqlite;

/// <summary>
/// Looks in a SQLite database for the views of the migrations (099). SQLite keeps the statement as it was written, so the
/// query is compared as a text.
/// </summary>
internal sealed class SqliteViewLookup(IDbSession session) : IViewLookup
{
    private readonly SqliteCatalog _catalog = new(session);

    /// <inheritdoc/>
    public async ValueTask<ViewFindings> LookForAsync(
        ResolvedView view,
        bool comparesQueries,
        CancellationToken cancellationToken
    )
    {
        var quoted = QuotedName(view);
        var found = await FoundAsync(view, cancellationToken).ConfigureAwait(false);

        if (found.Count == 0)
        {
            return new ViewFindings(quoted, IsThere: false);
        }

        var (type, sql) = found[0];

        if (type != "view")
        {
            return new ViewFindings(quoted, IsThere: true)
            {
                Differences = [$"{quoted} is a {type}, and the migrations made a view."],
            };
        }

        // The rest is told of a view that has the query of the migrations: its columns are written with it.
        return new ViewFindings(quoted, IsThere: true)
        {
            Warning =
                BodyOf(sql) == BodyOf(SqliteTranslation.Instance.Written(view))
                    ? null
                    : $"The view {quoted} has another query than the one that the migrations made. Drop it, and run the "
                        + "'CREATE VIEW' that 'goodb migration script' writes.",
        };
    }

    /// <inheritdoc/>
    public async ValueTask<string?> UnadoptedAsync(
        ResolvedView view,
        CancellationToken cancellationToken
    )
    {
        var quoted = QuotedName(view);
        var found = await FoundAsync(view, cancellationToken).ConfigureAwait(false);

        if (found.Count == 0)
        {
            return $"the view {quoted} is not there";
        }

        var (type, sql) = found[0];
        var declared = SqliteTranslation.Instance.Written(view);

        return type != "view" ? $"{quoted} is not the view of the file: it is a {type}"
            : BodyOf(sql) == BodyOf(declared) ? null
            : $"{quoted} is not the view of the file: its query is another one.\n  In the database: {sql}\n  In the file: {declared}";
    }

    /// <inheritdoc/>
    public string CreationOf(ResolvedView view) => "CREATE VIEW";

    /// <inheritdoc/>
    /// <remarks>SQLite has no policies, and keeps no rows of a view.</remarks>
    public ValueTask<IReadOnlyList<string>> RowSecurityUnderAsync(
        IReadOnlyList<ResolvedView> views,
        CancellationToken cancellationToken
    ) => ValueTask.FromResult<IReadOnlyList<string>>([]);

    /// <inheritdoc/>
    /// <remarks>SQLite has no policies, which a view could leave behind.</remarks>
    public ValueTask<IReadOnlyList<string>> UnheldReadsAsync(
        TableRef view,
        CancellationToken cancellationToken
    ) => ValueTask.FromResult<IReadOnlyList<string>>([]);

    private ValueTask<List<(string Type, string Sql)>> FoundAsync(
        ResolvedView view,
        CancellationToken cancellationToken
    ) =>
        _catalog.RowsAsync(
            "SELECT type, coalesce(sql, '') FROM main.sqlite_schema WHERE type IN ('table', 'view') AND name = @p1 COLLATE NOCASE",
            static x => (Type: x.GetValue<string>(0), Sql: x.GetValue<string>(1)),
            cancellationToken,
            SqliteRenderer.TableName(view.Name)
        );

    private static string QuotedName(ResolvedView view) =>
        SqliteRenderer.Instance.Quote(SqliteRenderer.TableName(view.Name));

    // From its name on: SQLite writes the words before it again.
    private static string BodyOf(string sql) =>
        CoalesceText.Joined(sql[Math.Max(0, sql.IndexOf('"'))..], DatabaseName.Sqlite);
}
