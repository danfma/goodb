using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;

namespace Goodb.Migrations.Applying.Sqlite;

/// <summary>Something of a database that has a statement of its own: an index, a trigger or a view.</summary>
internal sealed record SqliteObject(string Type, string Name, string Sql);

/// <summary>A column as a SQLite database declares it.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Type">Its declared type, which may be empty.</param>
/// <param name="IsFilled">Whether it has a default, or is the <c>rowid</c> of its table.</param>
internal sealed record SqliteDeclaredColumn(string Name, string Type, bool IsFilled);

/// <summary>What holds a name of the schema of a database.</summary>
/// <param name="Type">An index, a table, a view or a trigger.</param>
/// <param name="Table">The table that it is of.</param>
/// <param name="Sql">The SQL statement stored in <c>sqlite_schema</c>, or empty when none.</param>
internal sealed record SqliteHolder(string Type, string Table, string Sql);

/// <summary>What a SQLite database says of an index beside its columns.</summary>
internal sealed record SqliteIndexFacts(bool IsUnique, bool IsPartial);

/// <summary>A column of the key of an index; its name is null for an expression.</summary>
internal sealed record SqliteIndexColumn(string? Name, bool IsDescending, string Collation);

/// <summary>One column pair of a foreign key returned by <c>pragma_foreign_key_list</c> (084).</summary>
internal sealed record SqliteForeignKeyRow(
    long Id,
    string Target,
    string From,
    string To,
    string OnDelete,
    string OnUpdate
);

/// <summary>What a SQLite database says it holds, asked through a session.</summary>
internal sealed class SqliteCatalog(IDbSession session)
{
    /// <summary>The statement that made a table, or null when there is none of that name.</summary>
    public async ValueTask<string?> TableSqlAsync(string table, CancellationToken cancellationToken)
    {
        var found = await TextsAsync(
                "SELECT sql FROM main.sqlite_schema WHERE type = 'table' AND name = @p1 COLLATE NOCASE",
                cancellationToken,
                table
            )
            .ConfigureAwait(false);

        return found.Count == 0 ? null : found[0];
    }

    /// <summary>The columns of a table, those that the database computes and hides among them.</summary>
    public ValueTask<List<string>> ColumnsAsync(
        string table,
        CancellationToken cancellationToken
    ) => TextsAsync("SELECT name FROM pragma_table_xinfo(@p1, 'main')", cancellationToken, table);

    /// <summary>The columns of the primary key of a table, in key order.</summary>
    public ValueTask<List<string>> PrimaryKeyColumnsAsync(
        string table,
        CancellationToken cancellationToken
    ) =>
        TextsAsync(
            "SELECT name FROM pragma_table_info(@p1, 'main') WHERE pk > 0 ORDER BY pk",
            cancellationToken,
            table
        );

    /// <summary>The names of the unconditional unique indexes of a table.</summary>
    public ValueTask<List<string>> UniqueIndexNamesAsync(
        string table,
        CancellationToken cancellationToken
    ) =>
        TextsAsync(
            "SELECT name FROM pragma_index_list(@p1, 'main') WHERE \"unique\" = 1 AND partial = 0 ORDER BY seq",
            cancellationToken,
            table
        );

    /// <summary>The columns of a table or view, with what each one is declared as.</summary>
    public ValueTask<List<SqliteDeclaredColumn>> DeclaredColumnsAsync(
        string table,
        CancellationToken cancellationToken
    ) =>
        RowsAsync(
            // A column is filled by a default, by the row id, or by the expression that generates it (hidden 2 and 3).
            "SELECT name, type, (dflt_value IS NOT NULL OR hidden IN (2, 3) "
                + "OR (pk = 1 AND upper(type) = 'INTEGER' "
                + "AND (SELECT count(*) FROM pragma_table_xinfo(@p1, 'main') WHERE pk > 0) = 1)) "
                + "FROM pragma_table_xinfo(@p1, 'main')",
            static x => new SqliteDeclaredColumn(
                x.GetValue<string>(0),
                x.GetValue<string>(1),
                x.GetValue<long>(2) != 0
            ),
            cancellationToken,
            table
        );

    /// <summary>Whether what has the name is a <c>table</c> or a <c>view</c>; none when nothing has.</summary>
    public ValueTask<List<string>> RelationsAsync(
        string name,
        CancellationToken cancellationToken
    ) =>
        TextsAsync(
            "SELECT type FROM main.sqlite_schema WHERE type IN ('table', 'view') AND name = @p1 COLLATE NOCASE",
            cancellationToken,
            name
        );

    /// <summary>The indexes and triggers of a table that have a statement; those of its constraints have none.</summary>
    public ValueTask<List<SqliteObject>> AttachedAsync(
        string table,
        CancellationToken cancellationToken
    ) =>
        RowsAsync(
            "SELECT type, name, sql FROM main.sqlite_schema WHERE tbl_name = @p1 COLLATE NOCASE "
                + "AND type IN ('index', 'trigger') AND sql IS NOT NULL ORDER BY type, name",
            static x => new SqliteObject(
                x.GetValue<string>(0),
                x.GetValue<string>(1),
                x.GetValue<string>(2)
            ),
            cancellationToken,
            table
        );

    /// <summary>What has a name: more than one, as a trigger may have the name of an index.</summary>
    public ValueTask<List<SqliteHolder>> HoldersOfAsync(
        string name,
        CancellationToken cancellationToken
    ) =>
        RowsAsync(
            "SELECT type, tbl_name, coalesce(sql, '') FROM main.sqlite_schema WHERE name = @p1 COLLATE NOCASE",
            static x => new SqliteHolder(
                x.GetValue<string>(0),
                x.GetValue<string>(1),
                x.GetValue<string>(2)
            ),
            cancellationToken,
            name
        );

    /// <summary>What an index of a table is, apart from its columns.</summary>
    public async ValueTask<SqliteIndexFacts> IndexFactsAsync(
        string table,
        string index,
        CancellationToken cancellationToken
    )
    {
        var rows = await RowsAsync(
                "SELECT \"unique\", partial FROM pragma_index_list(@p1, 'main') WHERE name = @p2 COLLATE NOCASE",
                static x => new SqliteIndexFacts(
                    x.GetValue<long>(0) != 0,
                    x.GetValue<long>(1) != 0
                ),
                cancellationToken,
                table,
                index
            )
            .ConfigureAwait(false);

        return rows[0];
    }

    /// <summary>The columns of the key of an index, in order.</summary>
    public ValueTask<List<SqliteIndexColumn>> IndexColumnsAsync(
        string index,
        CancellationToken cancellationToken
    ) =>
        RowsAsync(
            // A column of no name is an expression; those that are not of the key are the row id and its like.
            "SELECT coalesce(name, ''), \"desc\", coalesce(coll, '') FROM pragma_index_xinfo(@p1, 'main') WHERE \"key\" = 1 ORDER BY seqno",
            static x =>
            {
                var name = x.GetValue<string>(0);

                return new SqliteIndexColumn(
                    name.Length == 0 ? null : name,
                    x.GetValue<long>(1) != 0,
                    x.GetValue<string>(2)
                );
            },
            cancellationToken,
            index
        );

    /// <summary>The foreign keys of a table, ordered by key id and column sequence (084).</summary>
    public ValueTask<List<SqliteForeignKeyRow>> ForeignKeysAsync(
        string table,
        CancellationToken cancellationToken
    ) =>
        RowsAsync(
            "SELECT f.id, f.\"table\", f.\"from\", "
                + "coalesce(f.\"to\", (SELECT name FROM pragma_table_info(f.\"table\", 'main') "
                + "WHERE pk = f.seq + 1), 'rowid'), f.on_delete, f.on_update "
                + "FROM pragma_foreign_key_list(@p1, 'main') f ORDER BY f.id, f.seq",
            static x => new SqliteForeignKeyRow(
                x.GetValue<long>(0),
                x.GetValue<string>(1),
                x.GetValue<string>(2),
                x.GetValue<string>(3),
                x.GetValue<string>(4),
                x.GetValue<string>(5)
            ),
            cancellationToken,
            table
        );

    /// <summary>The views, and the triggers of other tables, whose statements hold a name.</summary>
    public ValueTask<List<string>> ViewsAndTriggersNamingAsync(
        string name,
        CancellationToken cancellationToken
    ) =>
        TextsAsync(
            "SELECT type || ' \"' || name || '\"' FROM main.sqlite_schema WHERE type IN ('view', 'trigger') "
                + "AND tbl_name <> @p1 COLLATE NOCASE AND instr(sql, @p1) > 0 ORDER BY 1",
            cancellationToken,
            name
        );

    /// <summary>The views but that of <paramref name="name"/>, and the triggers, whose statements name it.</summary>
    public ValueTask<List<string>> ViewsAndTriggersMentioningAsync(
        string name,
        CancellationToken cancellationToken
    ) =>
        TextsAsync(
            "SELECT type || ' \"' || name || '\"' FROM main.sqlite_schema WHERE type IN ('view', 'trigger') "
                + "AND NOT (type = 'view' AND name = @p1 COLLATE NOCASE) "
                + $"AND ({SqliteTableGuard.NamedInStatementCondition(name)}) ORDER BY 1",
            cancellationToken,
            name
        );

    /// <summary>Whether the session has a temporary object of that name, which would stand before a table.</summary>
    public async ValueTask<bool> HasTemporaryAsync(
        string name,
        CancellationToken cancellationToken
    ) =>
        await NumberAsync(
                "SELECT count(*) FROM sqlite_temp_schema WHERE name = @p1 COLLATE NOCASE OR tbl_name = @p1 COLLATE NOCASE",
                cancellationToken,
                name
            )
            .ConfigureAwait(false) > 0;

    public ValueTask<long> NumberAsync(
        string query,
        CancellationToken cancellationToken,
        params string[] values
    ) => FirstNumberAsync(query, values, cancellationToken);

    public ValueTask<List<string>> TextsAsync(
        string query,
        CancellationToken cancellationToken,
        params string[] values
    ) => RowsAsync(query, static x => x.GetValue<string>(0), cancellationToken, values);

    /// <summary>Runs one statement that writes rows.</summary>
    /// <returns>How many rows it affected.</returns>
    public ValueTask<int> WriteAsync(string sql, CancellationToken cancellationToken) =>
        session.ExecuteAsync(new AdmittedStatement(new SqlStatement(sql)), cancellationToken);

    public async ValueTask ExecuteAsync(string sql, CancellationToken cancellationToken) =>
        await WriteAsync(sql, cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Runs one statement to its last row. A query that is only executed stops at its first, and what fails on a later
    /// one is not told.
    /// </summary>
    public async ValueTask RunToEndAsync(string statement, CancellationToken cancellationToken) =>
        await RowsAsync(statement, static _ => true, cancellationToken).ConfigureAwait(false);

    public async ValueTask<List<TRow>> RowsAsync<TRow>(
        string query,
        RowMaterializer<TRow> materialize,
        CancellationToken cancellationToken,
        params string[] values
    )
    {
        var statement = new SqlStatement(
            query,
            writer =>
            {
                for (var i = 0; i < values.Length; i++)
                {
                    writer.Write(i + 1, values[i]);
                }
            }
        );

        var rows = new List<TRow>();

        var answer = session.QueryAsync(
            new AdmittedStatement(statement),
            materialize,
            cancellationToken
        );

        await foreach (var row in answer.ConfigureAwait(false))
        {
            rows.Add(row);
        }

        return rows;
    }

    private async ValueTask<long> FirstNumberAsync(
        string query,
        string[] values,
        CancellationToken cancellationToken
    )
    {
        var rows = await RowsAsync(
                query,
                static x => x.GetValue<long>(0),
                cancellationToken,
                values
            )
            .ConfigureAwait(false);

        return rows[0];
    }
}
