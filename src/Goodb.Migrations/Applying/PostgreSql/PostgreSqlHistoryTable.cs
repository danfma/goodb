using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Migrations.Changes.PostgreSql;
using Goodb.PostgreSql;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Schema;
using SqlStatement = Goodb.Abstractions.Querying.SqlStatement;

namespace Goodb.Migrations.Applying.PostgreSql;

/// <summary>
/// The table <c>migration_history</c> of a database, in a schema of its own and always named with it (031). Reading it
/// takes no lock and creates nothing; who writes to it holds the lock of the database, and gives the session and the
/// transaction.
/// </summary>
internal sealed class PostgreSqlHistoryTable : IHistoryRecords
{
    public const string Name = "migration_history";

    // The table of earlier versions, which was in whatever schema the search path gave.
    private const string OlderName = "goodb_migration_history";

    private static readonly PostgreSqlRenderer Renderer = PostgreSqlRenderer.Instance;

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

    // Every schema but a temporary one of another session, which cannot be read.
    private const string OlderTables =
        "FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace "
        + $"WHERE c.relname = '{OlderName}' AND c.relkind IN ('r', 'p') AND c.relpersistence <> 't'";

    private readonly HistorySchema _schema;

    private readonly TableRef _table;

    public PostgreSqlHistoryTable(HistorySchema schema)
    {
        _schema = schema;
        _table = new TableRef(schema, Name);
    }

    public string Qualified => Renderer.QualifyTable(_table);

    /// <summary>
    /// The statement that creates the schema and the table where they are not there. It asks first: PostgreSQL wants the
    /// right to create before it looks whether there is anything to create.
    /// </summary>
    public string Creation
    {
        get
        {
            var table = Renderer.Render(
                new CreateTableStatement(
                    _table,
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

            var schema = PostgreSqlText.Literal(_schema);

            return PostgreSqlText.Block(
                $"BEGIN IF NOT EXISTS (SELECT 1 FROM pg_catalog.pg_namespace WHERE nspname = {schema}) "
                    + $"THEN CREATE SCHEMA {Renderer.Quote(_schema)}; END IF; "
                    + "IF NOT EXISTS (SELECT 1 FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n "
                    + $"ON n.oid = c.relnamespace WHERE n.nspname = {schema} AND c.relname = '{Name}') "
                    + $"THEN {table}; END IF; END"
            );
        }
    }

    /// <summary>
    /// What a script refuses with, as <c>apply</c> does: a history of an earlier version that has rows, in any schema,
    /// whose migrations would otherwise run again. The database says it, so its command carries the options here.
    /// </summary>
    /// <param name="migrationsDirectory">The directory as it was named, or null for the default one.</param>
    public string RefusalOfAnOlderHistory(string? migrationsDirectory)
    {
        const string Command = "'goodb migration baseline";

        var message = string.Format(
            System.Globalization.CultureInfo.InvariantCulture,
            DiagnosticDescriptors.OlderMigrationHistory.MessageFormat.ToString(
                System.Globalization.CultureInfo.InvariantCulture
            ),
            "%.goodb_migration_history"
        );

        // '%' stands for an argument in the format of RAISE.
        var options = ScriptCommand
            .Options(_schema == HistorySchema.Default ? null : _schema.Name, migrationsDirectory)
            .Replace("%", "%%");

        return PostgreSqlText.Block(
            "DECLARE older record; has_rows boolean; BEGIN "
                + $"FOR older IN SELECT n.nspname {OlderTables} LOOP "
                + "EXECUTE pg_catalog.format("
                + $"'SELECT EXISTS (SELECT 1 FROM %I.{OlderName})', older.nspname) INTO has_rows; "
                + "IF has_rows THEN RAISE EXCEPTION "
                + $"{PostgreSqlText.Literal("ORM246 " + message.Replace(Command, Command + options))}, older.nspname; "
                + "END IF; END LOOP; END"
        );
    }

    /// <exception cref="InvalidOperationException">The session is not of PostgreSQL.</exception>
    public static PostgreSqlHistoryTable Of(IDbSession session, HistorySchema schema) =>
        session.Dialect == DialectId.PostgreSql
            ? new PostgreSqlHistoryTable(schema)
            : throw new InvalidOperationException(
                $"Migrations are applied to PostgreSQL only; this is {session.Dialect}."
            );

    public async ValueTask<HistoryReading> ReadAsync(
        IDbSession session,
        CancellationToken cancellationToken
    )
    {
        var columns = await ReadAsync(
                session,
                new SqlStatement(
                    "SELECT a.attname::text FROM pg_catalog.pg_attribute a "
                        + "JOIN pg_catalog.pg_class c ON c.oid = a.attrelid "
                        + "JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace "
                        + $"WHERE n.nspname = $1 AND c.relname = '{Name}' AND a.attnum > 0 AND NOT a.attisdropped",
                    x => x.Write(1, _schema.Name)
                ),
                static x => x.GetValue<string>(0),
                cancellationToken
            )
            .ConfigureAwait(false);

        var isThere = columns.Count > 0;

        var older =
            isThere && Columns.Any(x => !columns.Contains(x.Name))
                ? Qualified
                : await OlderWithRowsAsync(session, cancellationToken).ConfigureAwait(false);

        if (older is not null)
        {
            var refusal = MigrationRefusal.Of(DiagnosticDescriptors.OlderMigrationHistory, older);

            return new HistoryReading(isThere, [], refusal);
        }

        if (!isThere)
        {
            return new HistoryReading(IsThere: false, [], null);
        }

        var records = await ReadAsync(
                session,
                new SqlStatement(
                    "SELECT \"name\", \"hash\", \"position\", \"applied_at\", \"tool_version\", \"how\", \"sql\" "
                        + $"FROM {Qualified} ORDER BY \"position\", \"name\""
                ),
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
        await session
            .ExecuteAsync(new AdmittedStatement(new SqlStatement(Creation)), cancellationToken)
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
                        Insertion("$1", "$2", "$3", "$4", "$5"),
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
                        $"UPDATE {Qualified} SET \"sql\" = $1 WHERE \"name\" = $2",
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
        var ofSql = sql is null ? string.Empty : ", \"sql\" = $3";

        var written = await session
            .ExecuteAsync(
                new AdmittedStatement(
                    new SqlStatement(
                        $"UPDATE {Qualified} SET \"hash\" = $1{ofSql} WHERE \"name\" = $2",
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
                        $"DELETE FROM {Qualified} WHERE \"name\" = $1",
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
            $"{Name} holds '{written}', which Goodb did not write."
        );

    // An earlier table with rows, as 'schema.table', or null. One that may not be read is taken to have them.
    private static async ValueTask<string?> OlderWithRowsAsync(
        IDbSession session,
        CancellationToken cancellationToken
    )
    {
        var found = await ReadAsync(
                session,
                new SqlStatement(
                    "SELECT n.nspname::text, pg_catalog.has_schema_privilege(n.oid, 'USAGE') "
                        + $"AND pg_catalog.has_table_privilege(c.oid, 'SELECT') {OlderTables} ORDER BY 1"
                ),
                static x => (Schema: x.GetValue<string>(0), IsReadable: x.GetValue<bool>(1)),
                cancellationToken
            )
            .ConfigureAwait(false);

        foreach (var (schema, isReadable) in found)
        {
            var table = $"{Renderer.Quote(schema)}.{OlderName}";

            if (!isReadable)
            {
                return table;
            }

            var hasRows = await ReadAsync(
                    session,
                    new SqlStatement($"SELECT EXISTS (SELECT 1 FROM {table})"),
                    static x => x.GetValue<bool>(0),
                    cancellationToken
                )
                .ConfigureAwait(false);

            if (hasRows[0])
            {
                return table;
            }
        }

        return null;
    }

    private static async ValueTask<List<TRow>> ReadAsync<TRow>(
        IDbSession session,
        SqlStatement statement,
        RowMaterializer<TRow> materialize,
        CancellationToken cancellationToken
    )
    {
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
}
