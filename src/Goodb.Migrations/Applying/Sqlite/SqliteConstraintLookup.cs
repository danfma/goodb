using Goodb.Abstractions.Providers;
using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;

namespace Goodb.Migrations.Applying.Sqlite;

/// <summary>
/// Looks in a SQLite database for the constraints and foreign keys of every live table using
/// <c>PRAGMA table_info</c>, <c>PRAGMA index_list</c>, <c>PRAGMA foreign_key_list</c>, and the lexical
/// <see cref="SqliteTableDefinition"/> reader for check constraint names and for when a foreign key is checked. A table
/// that the database does not hold is left out of the comparison.
/// </summary>
internal sealed class SqliteConstraintLookup(IDbSession session) : IConstraintLookup
{
    private readonly SqliteCatalog _catalog = new(session);

    /// <inheritdoc/>
    public async ValueTask<ConstraintCatalogReview> ReviewAsync(
        IReadOnlyList<PhysicalTable> tables,
        CancellationToken cancellationToken
    )
    {
        var relevant = tables
            .Where(x => SqliteConstraintDialect.ExpectedOf(x).Count > 0 || x.ForeignKeys.Count > 0)
            .ToList();

        if (relevant.Count == 0)
        {
            return ConstraintCatalogReview.Empty;
        }

        var inspected = new List<InspectedTable>(relevant.Count);

        foreach (var table in relevant)
        {
            var name = SqliteRenderer.TableName(table.Table);

            var sql = await _catalog.TableSqlAsync(name, cancellationToken).ConfigureAwait(false);

            if (sql is null)
            {
                continue;
            }

            var actual = await ReadTableAsync(table, name, sql, cancellationToken)
                .ConfigureAwait(false);

            inspected.Add(new InspectedTable(table, actual));
        }

        return ConstraintAgreement.Compare(inspected, SqliteConstraintDialect.Instance);
    }

    private async ValueTask<FoundTableConstraints> ReadTableAsync(
        PhysicalTable table,
        string name,
        string sql,
        CancellationToken cancellationToken
    )
    {
        var expected = SqliteConstraintDialect.ExpectedOf(table);

        var hasPrimaryKey = expected.Any(x => x.Kind == ConstraintIrKind.PrimaryKey);
        var hasUniques = expected.Any(x => x.Kind == ConstraintIrKind.Unique);

        var hasChecks = expected.Any(x =>
            x.Kind is ConstraintIrKind.Check or ConstraintIrKind.Regex
        );

        var primaryKey = hasPrimaryKey
            ? await ReadPrimaryKeyAsync(name, cancellationToken).ConfigureAwait(false)
            : null;

        var uniques = hasUniques
            ? await ReadUniquesAsync(name, cancellationToken).ConfigureAwait(false)
            : [];

        var checks = hasChecks ? ChecksOf(sql) : [];

        var foreignKeys =
            table.ForeignKeys.Count > 0
                ? await ReadForeignKeysAsync(name, sql, cancellationToken).ConfigureAwait(false)
                : [];

        return new FoundTableConstraints(primaryKey, uniques, checks, foreignKeys);
    }

    private async ValueTask<FoundKeyConstraint?> ReadPrimaryKeyAsync(
        string tableName,
        CancellationToken cancellationToken
    )
    {
        var columns = await _catalog
            .PrimaryKeyColumnsAsync(tableName, cancellationToken)
            .ConfigureAwait(false);

        return columns.Count == 0 ? null : new FoundKeyConstraint(null, columns);
    }

    private async ValueTask<List<FoundKeyConstraint>> ReadUniquesAsync(
        string tableName,
        CancellationToken cancellationToken
    )
    {
        var indexNames = await _catalog
            .UniqueIndexNamesAsync(tableName, cancellationToken)
            .ConfigureAwait(false);

        var uniques = new List<FoundKeyConstraint>(indexNames.Count);

        foreach (var indexName in indexNames)
        {
            var columns = await _catalog
                .IndexColumnsAsync(indexName, cancellationToken)
                .ConfigureAwait(false);

            if (columns.Count > 0 && columns.All(x => x.Name is not null))
            {
                uniques.Add(new FoundKeyConstraint(indexName, [.. columns.Select(x => x.Name!)]));
            }
        }

        return uniques;
    }

    private async ValueTask<List<FoundForeignKey>> ReadForeignKeysAsync(
        string tableName,
        string sql,
        CancellationToken cancellationToken
    )
    {
        var rows = await _catalog
            .ForeignKeysAsync(tableName, cancellationToken)
            .ConfigureAwait(false);

        var checkTimes = SqliteForeignKeyCheckTimes.Read(sql);

        return [.. rows.GroupBy(x => x.Id).Select(x => ForeignKeyOf([.. x], checkTimes))];
    }

    private static FoundForeignKey ForeignKeyOf(
        IReadOnlyList<SqliteForeignKeyRow> rows,
        SqliteForeignKeyCheckTimes checkTimes
    )
    {
        var target = rows[0].Target;
        var columns = rows.Select(x => new ForeignKeyColumn(x.From, x.To)).ToList();

        return new FoundForeignKey(
            Name: null,
            new TableRef(null, target),
            columns,
            DeleteActionFromText(rows[0].OnDelete),
            []
        )
        {
            CheckTime = checkTimes.Of(target, columns),
            UpdateAction = UpdateActionFromText(rows[0].OnUpdate),
        };
    }

    private static List<FoundCheck> ChecksOf(string sql) =>
        [
            .. SqliteTableDefinition
                .Of(sql)
                .Rules.Where(x => x.Kind == SqliteRuleKind.Check && x.Name is not null)
                .Select(x => new FoundCheck(x.Name!)),
        ];

    private static string? UpdateActionFromText(string text) =>
        string.Equals(text, "NO ACTION", StringComparison.OrdinalIgnoreCase) ? null : text;

    private static DatabaseDeleteAction DeleteActionFromText(string text)
    {
        if (string.Equals(text, "CASCADE", StringComparison.OrdinalIgnoreCase))
        {
            return DatabaseDeleteAction.Cascade;
        }

        if (string.Equals(text, "SET NULL", StringComparison.OrdinalIgnoreCase))
        {
            return DatabaseDeleteAction.SetNull;
        }

        if (string.Equals(text, "SET DEFAULT", StringComparison.OrdinalIgnoreCase))
        {
            return DatabaseDeleteAction.SetDefault;
        }

        if (string.Equals(text, "RESTRICT", StringComparison.OrdinalIgnoreCase))
        {
            return DatabaseDeleteAction.Restrict;
        }

        return DatabaseDeleteAction.NoAction;
    }
}
