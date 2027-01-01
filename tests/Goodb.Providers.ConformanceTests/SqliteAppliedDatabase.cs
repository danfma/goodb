using System.Text.RegularExpressions;
using Goodb.Abstractions.Providers;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Files;
using Goodb.Provider.Sqlite;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Schema;
using Microsoft.Data.Sqlite;
using SQLitePCL;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>An empty SQLite database in a file of its own, that migrations are applied to.</summary>
internal sealed class SqliteAppliedDatabase : IAsyncDisposable
{
    public const string ToolVersion = "1.2.3";

    private readonly DirectoryInfo _directory;

    private SqliteAppliedDatabase(DirectoryInfo directory)
    {
        _directory = directory;
        ConnectionString = $"Data Source={Path.Combine(directory.FullName, "db.sqlite")}";
        DataSource = GoodbSqlite.CreateDataSource(ConnectionString);
    }

    public string ConnectionString { get; }

    public IDataSource DataSource { get; }

    public static SqliteAppliedDatabase Create() =>
        new(System.IO.Directory.CreateTempSubdirectory("goodb-migrations-"));

    /// <summary>A database that has nothing and that no statement can leave, as <c>mark --converted</c> asks for.</summary>
    public static IDataSource EmptyInMemory() =>
        GoodbSqlite.CreateDataSource(
            $"Data Source=empty_{Guid.NewGuid():N};Mode=Memory;Cache=Shared",
            new SqliteOptions
            {
                ConfigureConnection = x =>
                    raw.sqlite3_limit(x.Handle, raw.SQLITE_LIMIT_ATTACHED, 0),
            }
        );

    public Task<ApplyReport> ApplyAsync(params string[] texts) =>
        ApplyAsync(SqliteDirectory(texts));

    public async Task<ApplyReport> ApplyAsync(IMigrationSource source) =>
        await new MigrationApplier(DataSource, ToolVersion).ApplyAsync(
            source,
            allowDestructive: true
        );

    /// <summary>Applies and expects that nothing refuses.</summary>
    public async Task AppliesAsync(params string[] texts)
    {
        var report = await ApplyAsync(texts);

        await Assert.That(report.Refusal?.Message).IsNull();
    }

    /// <summary>What differs between this database and one made at once of what the migrations give.</summary>
    public async Task<string> DifferenceAsync(params string[] texts)
    {
        var final = SqliteDirectory(texts).Directory.Replayed.Final;
        var lowered = DatabaseLowering.Lower(final.Modules, NamingConvention.SnakeCase);

        await using var created = Create();

        foreach (var sql in RepositorySchemas.Statements(lowered, SqliteRenderer.Instance))
        {
            await created.ExecuteAsync(sql);
        }

        var expected = await DatabaseCatalog.OfMigratedSqliteAsync(created.ConnectionString);
        var actual = await DatabaseCatalog.OfMigratedSqliteAsync(ConnectionString);

        return string.Join(
            '\n',
            actual
                .Except(expected)
                .Select(x => "has " + x)
                .Concat(expected.Except(actual).Select(x => "lacks " + x))
        );
    }

    public async Task ExecuteAsync(string sql)
    {
        await using var connection = await OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>
    /// Runs a script as <c>sqlite3 -bail</c> does: on a connection of its own, up to the first statement that fails,
    /// which leaves its transaction to the end of the connection. The lines of the shell are not statements.
    /// </summary>
    /// <returns>What the statement that failed said, or nothing.</returns>
    public async Task<string> RunScriptAsync(string script)
    {
        var statements = string.Join('\n', script.Split('\n').Where(x => !x.StartsWith('.')));

        await using var connection = new SqliteConnection(ConnectionString + ";Pooling=False");
        await connection.OpenAsync();
        connection.CreateCollation("goodb_decimal", string.CompareOrdinal);
        await using var command = connection.CreateCommand();
        command.CommandText = statements;

        try
        {
            // Each result is asked for: what fails after a statement that gives rows is otherwise not told.
            await using var reader = await command.ExecuteReaderAsync();

            while (await reader.NextResultAsync()) { }
        }
        catch (SqliteException failure)
        {
            return failure.Message;
        }

        return string.Empty;
    }

    /// <summary>Each row as its values written as SQL, joined by <c>|</c>.</summary>
    public async Task<List<string>> RowsAsync(string sql)
    {
        await using var connection = await OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();

        while (await reader.ReadAsync())
        {
            rows.Add(
                string.Join(
                    '|',
                    Enumerable
                        .Range(0, reader.FieldCount)
                        .Select(x => reader.IsDBNull(x) ? "NULL" : reader.GetValue(x).ToString())
                )
            );
        }

        return rows;
    }

    /// <summary>Every row of a table, with its columns in the order of their names.</summary>
    public async Task<List<string>> DataAsync(string table)
    {
        var columns = await RowsAsync(
            $"SELECT name FROM pragma_table_info('{table}') ORDER BY name"
        );

        var values = string.Join(", ", columns.Select(x => $"quote(\"{x}\")"));

        var rows = await RowsAsync($"SELECT {values} FROM \"{table}\"");

        return [.. rows.Order(StringComparer.Ordinal)];
    }

    public async Task<string> TableSqlAsync(string table) =>
        (await RowsAsync($"SELECT sql FROM sqlite_schema WHERE name = '{table}'"))[0];

    /// <summary>Makes a table again, by hand, with another statement over the same columns, and its rows.</summary>
    public async Task RewriteAsync(string table, Func<string, string> rewrite)
    {
        var sql = await TableSqlAsync(table);
        var rewritten = rewrite(sql);

        await Assert.That(rewritten).IsNotEqualTo(sql);

        await ExecuteAsync(
            $"""
            PRAGMA foreign_keys = OFF;
            CREATE TABLE "by_hand" AS SELECT * FROM "{table}";
            DROP TABLE "{table}";
            {rewritten};
            INSERT INTO "{table}" SELECT * FROM "by_hand";
            DROP TABLE "by_hand";
            """
        );
    }

    /// <summary>Gives the one foreign key of a table another name.</summary>
    public Task RenameForeignKeyAsync(string table, string name) =>
        RewriteAsync(
            table,
            x =>
                Regex.Replace(
                    x,
                    "CONSTRAINT \"[^\"]*\" FOREIGN KEY",
                    $"CONSTRAINT \"{name}\" FOREIGN KEY"
                )
        );

    /// <summary>Everything the database holds: each statement of its schema and each row of each table.</summary>
    public async Task<List<string>> EverythingAsync()
    {
        var everything = await RowsAsync(
            "SELECT type, name, sql FROM sqlite_schema WHERE sql IS NOT NULL ORDER BY type, name"
        );

        var tables = await RowsAsync(
            "SELECT name FROM sqlite_schema WHERE type = 'table' ORDER BY name"
        );

        foreach (var table in tables)
        {
            var rows = await DataAsync(table);
            everything.AddRange(rows.Select(x => $"{table}: {x}"));
        }

        return everything;
    }

    /// <summary>Whether a session of the data source, as one that a run had, enforces foreign keys.</summary>
    public async Task<long> ForeignKeysOfASessionAsync()
    {
        await using var session = await DataSource.OpenAsync();

        return await new SqliteCatalog(session).NumberAsync(
            "PRAGMA foreign_keys",
            CancellationToken.None
        );
    }

    public Task<List<string>> RecordedSqlAsync() =>
        RowsAsync("SELECT sql FROM goodb_migration_history ORDER BY position");

    public ValueTask DisposeAsync()
    {
        using (var connection = new SqliteConnection(ConnectionString))
        {
            SqliteConnection.ClearPool(connection);
        }

        _directory.Delete(recursive: true);

        return ValueTask.CompletedTask;
    }

    private async Task<SqliteConnection> OpenAsync()
    {
        var connection = new SqliteConnection(ConnectionString);
        await connection.OpenAsync();

        // A table of a Decimal names it; nothing here sorts by it.
        connection.CreateCollation("goodb_decimal", string.CompareOrdinal);

        // An index over a fallback of a Float names it.
        connection.CreateFunction(
            "goodb_single",
            static (double? value) => (double?)(float?)value,
            isDeterministic: true
        );

        return connection;
    }
}
