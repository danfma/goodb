using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Schema;
using SqlStatement = Goodb.Abstractions.Querying.SqlStatement;

namespace Goodb.Migrations.Applying.Sqlite;

/// <summary>
/// The history of migrations on SQLite, which has no schemas: the table <c>goodb_migration_history</c> (031). Under
/// another name for the schema of the history, that name takes the place of <c>goodb</c>, so that two applications in
/// one database keep two histories.
/// </summary>
internal sealed class SqliteHistoryTable : IHistoryRecords
{
    private const string Suffix = "_migration_history";

    private static readonly SqliteRenderer Renderer = SqliteRenderer.Instance;

    private static readonly (string Name, GoodbType Type, bool IsKey, string? Default)[] Columns =
    [
        ("name", GoodbType.From("String"), true, null),
        ("hash", GoodbType.From("String"), false, null),
        ("position", GoodbType.From("Int"), false, null),
        ("applied_at", GoodbType.From("DateTime"), false, ColumnDefaults.Now),
        ("tool_version", GoodbType.From("String"), false, null),
        ("how", GoodbType.From("String"), false, null),
        ("sql", GoodbType.From("String"), false, null),
    ];

    public SqliteHistoryTable(HistorySchema schema) => Name = NameIn(schema);

    public string Name { get; }

    public string Qualified => Renderer.Quote(Name);

    /// <summary>The statement that creates the table where it is not there.</summary>
    public string Creation =>
        Renderer.Render(
            new CreateTableStatement(
                new TableRef(null, Name),
                [
                    .. Columns.Select(x => new ColumnDef(
                        x.Name,
                        x.Type,
                        NotNull: true,
                        x.IsKey,
                        x.Default
                    )),
                ]
            )
        );

    /// <summary>The name of the table of the history of an application.</summary>
    public static string NameIn(HistorySchema schema) => schema.Name + Suffix;

    /// <exception cref="InvalidOperationException">The session is not of SQLite.</exception>
    public static SqliteHistoryTable Of(IDbSession session, HistorySchema schema) =>
        session.Dialect == DialectId.Sqlite
            ? new SqliteHistoryTable(schema)
            : throw new InvalidOperationException(
                $"This history is that of a SQLite database; this is {session.Dialect}."
            );

    // A table of that name without these columns is that of an earlier version, or of something else. Unlike on
    // PostgreSQL, an empty one is in the way too, since the history has its name.
    public async ValueTask<HistoryReading> ReadAsync(
        IDbSession session,
        CancellationToken cancellationToken
    )
    {
        var catalog = new SqliteCatalog(session);
        var columns = await catalog.ColumnsAsync(Name, cancellationToken).ConfigureAwait(false);

        if (columns.Count == 0)
        {
            return new HistoryReading(IsThere: false, [], null);
        }

        if (Columns.Any(x => !columns.Contains(x.Name, SqliteNameComparer.Instance)))
        {
            var refusal = MigrationRefusal.Of(
                DiagnosticDescriptors.OlderMigrationHistory,
                Qualified
            );

            return new HistoryReading(IsThere: true, [], refusal);
        }

        var records = await catalog
            .RowsAsync(
                "SELECT \"name\", \"hash\", \"position\", \"applied_at\", \"tool_version\", \"how\", \"sql\" "
                    + $"FROM {Qualified} ORDER BY \"position\", \"name\"",
                static x => new HistoryRecord(
                    Recorded(MigrationName.From(x.GetValue<string>(0)), x.GetValue<string>(0)),
                    Recorded(MigrationHash.From(x.GetValue<string>(1)), x.GetValue<string>(1)),
                    x.GetValue<int>(2),
                    x.GetValue<DateTime>(3),
                    x.GetValue<string>(4),
                    Enum.Parse<RecordedBy>(x.GetValue<string>(5), ignoreCase: true),
                    x.GetValue<string>(6)
                ),
                cancellationToken
            )
            .ConfigureAwait(false);

        return new HistoryReading(IsThere: true, records, null);
    }

    public async ValueTask CreateIfMissingAsync(
        IDbSession session,
        CancellationToken cancellationToken
    ) =>
        await new SqliteCatalog(session)
            .ExecuteAsync(Creation, cancellationToken)
            .ConfigureAwait(false);

    /// <summary>
    /// The statement that records a migration after those that are there, with each value as the SQL that gives it: a
    /// placeholder or a literal.
    /// </summary>
    public string Insertion(string name, string hash, string toolVersion, string how, string sql) =>
        $"INSERT INTO {Qualified} (\"name\", \"hash\", \"position\", \"tool_version\", \"how\", \"sql\") "
        + $"VALUES ({name}, {hash}, (SELECT coalesce(max(\"position\"), 0) + 1 FROM {Qualified}), "
        + $"{toolVersion}, {how}, {sql})";

    public async ValueTask RecordAsync(
        IDbSession session,
        PreparedMigration migration,
        RecordedBy how,
        string toolVersion,
        CancellationToken cancellationToken
    )
    {
        var ran = how is RecordedBy.Apply or RecordedBy.Script ? migration.Sql : string.Empty;

        await session
            .ExecuteAsync(
                new AdmittedStatement(
                    new SqlStatement(
                        Insertion("@p1", "@p2", "@p3", "@p4", "@p5"),
                        x =>
                        {
                            x.Write(1, migration.File.Name.Value);
                            x.Write(2, migration.Hash.Value);
                            x.Write(3, toolVersion);
                            x.Write(4, NameOf(how));
                            x.Write(5, ran);
                        }
                    )
                ),
                cancellationToken
            )
            .ConfigureAwait(false);
    }

    public async ValueTask RewriteSqlAsync(
        IDbSession session,
        string name,
        string sql,
        CancellationToken cancellationToken
    ) =>
        await session
            .ExecuteAsync(
                new AdmittedStatement(
                    new SqlStatement(
                        $"UPDATE {Qualified} SET \"sql\" = @p1 WHERE \"name\" = @p2",
                        x =>
                        {
                            x.Write(1, sql);
                            x.Write(2, name);
                        }
                    )
                ),
                cancellationToken
            )
            .ConfigureAwait(false);

    public async ValueTask<bool> RewriteRecordAsync(
        IDbSession session,
        string name,
        MigrationHash hash,
        string? sql,
        CancellationToken cancellationToken
    )
    {
        var ofSql = sql is null ? string.Empty : ", \"sql\" = @p3";

        var written = await session
            .ExecuteAsync(
                new AdmittedStatement(
                    new SqlStatement(
                        $"UPDATE {Qualified} SET \"hash\" = @p1{ofSql} WHERE \"name\" = @p2",
                        x =>
                        {
                            x.Write(1, hash.Value);
                            x.Write(2, name);

                            if (sql is not null)
                            {
                                x.Write(3, sql);
                            }
                        }
                    )
                ),
                cancellationToken
            )
            .ConfigureAwait(false);

        return written > 0;
    }

    public async ValueTask<bool> ForgetAsync(
        IDbSession session,
        string name,
        CancellationToken cancellationToken
    )
    {
        var removed = await session
            .ExecuteAsync(
                new AdmittedStatement(
                    new SqlStatement(
                        $"DELETE FROM {Qualified} WHERE \"name\" = @p1",
                        x => x.Write(1, name)
                    )
                ),
                cancellationToken
            )
            .ConfigureAwait(false);

        return removed > 0;
    }

    /// <summary>As the column <c>how</c> writes it.</summary>
    public static string NameOf(RecordedBy how) => how.ToString().ToLowerInvariant();

    private static TValue Recorded<TValue>(TValue? value, string written)
        where TValue : struct =>
        value
        ?? throw new InvalidOperationException(
            $"The history of migrations holds '{written}', which Goodb did not write."
        );
}
