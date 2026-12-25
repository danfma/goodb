using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Applying;

/// <summary>
/// The table <c>goodb_migration_history</c> of a database (031). Reading it takes no lock and creates nothing; who
/// writes to it holds the lock of the database, and gives the session and the transaction.
/// </summary>
internal sealed class HistoryTable
{
    public const string Name = "goodb_migration_history";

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

    private readonly TableRef _table;

    private HistoryTable(TableRef table) => _table = table;

    private string Qualified => Renderer.QualifyTable(_table);

    /// <summary>The statement that creates the table if it is not there.</summary>
    public string Creation =>
        Renderer.Render(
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

    /// <summary>The table of the schema that the search path of whoever runs a script gives.</summary>
    public static HistoryTable Unqualified { get; } = new(new TableRef(null, Name));

    /// <summary>
    /// The table of the current schema of the session, named with it, so that a <c>sql</c> block that changes the
    /// search path does not move it.
    /// </summary>
    public static async ValueTask<HistoryTable> OfAsync(
        IDbSession session,
        CancellationToken cancellationToken
    )
    {
        if (session.Dialect != DialectId.PostgreSql)
        {
            throw new InvalidOperationException(
                $"Migrations are applied to PostgreSQL only; this is {session.Dialect}."
            );
        }

        var schemas = await ReadAsync(
                session,
                new PreparedStatement("SELECT coalesce(current_schema(), '')::text"),
                static x => x.GetValue<string>(0),
                cancellationToken
            )
            .ConfigureAwait(false);

        return schemas[0].Length > 0
            ? new HistoryTable(new TableRef(schemas[0], Name))
            : throw new InvalidOperationException(
                "The search path of the connection names no schema for the history of migrations."
            );
    }

    public async ValueTask<HistoryReading> ReadAsync(
        IDbSession session,
        CancellationToken cancellationToken
    )
    {
        var columns = await ReadAsync(
                session,
                new PreparedStatement(
                    "SELECT attname::text FROM pg_attribute WHERE attrelid = to_regclass($1) AND attnum > 0 "
                        + "AND NOT attisdropped",
                    x => x.Write(1, Qualified)
                ),
                static x => x.GetValue<string>(0),
                cancellationToken
            )
            .ConfigureAwait(false);

        if (columns.Count == 0)
        {
            return new HistoryReading(IsThere: false, [], null);
        }

        if (Columns.Any(x => !columns.Contains(x.Name)))
        {
            var older = MigrationRefusal.Of(DiagnosticDescriptors.OlderMigrationHistory, Name);

            return new HistoryReading(IsThere: true, [], older);
        }

        var records = await ReadAsync(
                session,
                new PreparedStatement(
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
            .ExecuteAsync(new PreparedStatement(Creation), cancellationToken)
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
                new PreparedStatement(
                    Insertion("$1", "$2", "$3", "$4", "$5"),
                    x =>
                    {
                        x.Write(1, migration.File.Name.Value);
                        x.Write(2, migration.Hash.Value);
                        x.Write(3, toolVersion);
                        x.Write(4, NameOf(how));
                        x.Write(5, ran);
                    }
                ),
                cancellationToken
            )
            .ConfigureAwait(false);
    }

    /// <summary>Removes the record of a migration; false when there is none.</summary>
    public async ValueTask<bool> ForgetAsync(
        IDbSession session,
        string name,
        CancellationToken cancellationToken
    )
    {
        var removed = await session
            .ExecuteAsync(
                new PreparedStatement(
                    $"DELETE FROM {Qualified} WHERE \"name\" = $1",
                    x => x.Write(1, name)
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

    private static async ValueTask<List<TRow>> ReadAsync<TRow>(
        IDbSession session,
        PreparedStatement statement,
        RowMaterializer<TRow> materialize,
        CancellationToken cancellationToken
    )
    {
        var rows = new List<TRow>();
        var answer = session.QueryAsync(statement, materialize, cancellationToken);

        await foreach (var row in answer.ConfigureAwait(false))
        {
            rows.Add(row);
        }

        return rows;
    }
}
