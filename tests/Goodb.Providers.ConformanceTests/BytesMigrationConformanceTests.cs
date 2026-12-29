using Goodb.Abstractions.Migrations;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Authoring;
using Goodb.Migrations.Files;
using Goodb.Migrations.Recording;
using Goodb.Provider.PostgreSql;
using Goodb.SourceGeneration.Parsing;
using Goodb.Testing.PostgreSql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>054: migrations of <c>Bytes</c>: <c>create</c>, a column over rows, <c>script</c> and <c>baseline</c>.</summary>
public sealed class BytesMigrationConformanceTests
{
    private const string First =
        "module app; entity Doc { id: Int @primary; data: Bytes @max_length(8); }";

    private const string Second = """
        module app;
        entity Doc { id: Int @primary; data: Bytes @max_length(8) @unique; preview: Bytes? @length(2, 2); }
        """;

    private const string Base =
        "create module app; create entity app.Doc { id: Int @primary; data: Bytes @max_length(8); }";

    private const string AddPreview =
        "alter entity app.Doc { add preview: Bytes? @length(2, 2); add @unique(data); }";

    [Test]
    public async Task What_create_writes_runs_over_rows_on_PostgreSQL()
    {
        await using var database = await PostgresDatabase.CreateAsync();
        await using var source = GoodbPostgres.CreateDataSource(database.ConnectionString);
        using var project = new AuthoredProject();

        await ApplyAsync(source, project.Create(First, PostgreSqlMigrationDatabase.Instance));

        await ExecuteAsync(
            database.ConnectionString,
            "INSERT INTO app.doc VALUES (1, '\\x00ff'), (2, ''::bytea)"
        );

        var second = project.Create(Second, PostgreSqlMigrationDatabase.Instance);
        await ApplyAsync(source, second);

        await using var created = await CreatedAsync(second.InFileOrder.Replay.Final);

        await Assert
            .That(
                await DifferenceAsync(
                    created,
                    second.InFileOrder.Replay.Final,
                    database.ConnectionString
                )
            )
            .IsEqualTo(string.Empty);

        await Assert.That(project.WritesNothingMore(Second)).IsTrue();

        await Assert.That(MigrationScript.Write(second.Sequence, "1").Script!).Contains("bytea");
    }

    [Test]
    public async Task What_create_writes_runs_over_rows_on_SQLite()
    {
        await using var database = SqliteAppliedDatabase.Create();
        using var project = new AuthoredProject();

        await database.ApplyAsync(project.Create(First, SqliteMigrationDatabase.Instance));
        await database.ExecuteAsync("INSERT INTO \"app.doc\" VALUES (1, x'00ff'), (2, x'')");
        var second = project.Create(Second, SqliteMigrationDatabase.Instance);
        var report = await database.ApplyAsync(second);

        await Assert.That(report.Refusal?.Message).IsNull();

        await Assert
            .That(
                await database.RowsAsync("SELECT hex(data), preview FROM \"app.doc\" ORDER BY id")
            )
            .IsEquivalentTo(["00FF|NULL", "|NULL"]);

        await Assert.That(project.WritesNothingMore(Second)).IsTrue();

        await using var scripted = SqliteAppliedDatabase.Create();

        // The second one rebuilds the table, which no script does.
        var script = MigrationScript.Write(
            second.Sequence,
            SqliteAppliedDatabase.ToolVersion,
            to: 1
        );

        await Assert.That(script.Refusal?.Message).IsNull();
        await Assert.That(await scripted.RunScriptAsync(script.Script!)).IsEqualTo(string.Empty);
        await Assert.That(await scripted.TableSqlAsync("app.doc")).Contains("BLOB");
    }

    [Test]
    public async Task A_baseline_records_the_bytes_a_database_has()
    {
        var directory = Directory(("base", Base), ("add_preview", AddPreview));

        await using var created = await CreatedAsync(
            Directory(("base", Base)).InFileOrder.Replay.Final
        );

        await using var source = GoodbPostgres.CreateDataSource(created.ConnectionString);

        var report = await new MigrationRecorder(directory, source, "1").BaselineAsync(through: 1);
        var applied = await new MigrationApplier(source, "1").ApplyAsync(directory);

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(applied.Refusal?.Message).IsNull();
        await Assert.That(applied.Applied).IsEquivalentTo(["0002_add_preview"]);
    }

    private static async Task ApplyAsync(
        Goodb.Abstractions.Providers.IDataSource source,
        PreparedDirectory directory
    )
    {
        var report = await new MigrationApplier(source, "1").ApplyAsync(directory);

        await Assert.That(report.Refusal?.Message).IsNull();
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new Npgsql.NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new Npgsql.NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    // A folder that 'create' writes its migrations in.
    private sealed class AuthoredProject : IDisposable
    {
        private readonly string _directory = System
            .IO.Directory.CreateTempSubdirectory("goodb-bytes-")
            .FullName;

        private int Count => System.IO.Directory.EnumerateFiles(_directory, "*.goml").Count();

        public PreparedDirectory Create(
            string schema,
            Goodb.Migrations.Applying.IMigrationDatabase database
        )
        {
            Author(schema);

            return PreparedDirectory.Of(
                ReadableDirectory.From(new MigrationDirectory(_directory).Read()).Directory!,
                database
            );
        }

        public bool WritesNothingMore(string schema)
        {
            var before = Count;
            Author(schema);

            return Count == before;
        }

        public void Dispose() => System.IO.Directory.Delete(_directory, recursive: true);

        private void Author(string schema) =>
            new MigrationAuthor(
                new Goodb.Migrations.Authoring.Files.AuthoredDirectory(_directory)
            ).Create(new MigrationRequest([new SchemaSource("schema.goql", schema, "snake_case")]));
    }
}
