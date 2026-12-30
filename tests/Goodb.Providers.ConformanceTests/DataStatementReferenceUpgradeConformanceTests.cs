using System.Diagnostics;
using System.Runtime.CompilerServices;
using Goodb.Abstractions.Migrations;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Authoring;
using Goodb.Migrations.Authoring.Files;
using Goodb.Migrations.Changes;
using Goodb.Migrations.Files;
using Goodb.Migrations.Recording;
using Goodb.Migrations.Status;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Parsing.Migrations;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Applied <c>.goml</c> migrations whose data statements wrote or compared a reference directly
/// (<c>t.boss = 1</c>, <c>t.boss == 1</c>) are refused with <c>ORM239</c>, converted by
/// <c>tooling/convert-annotations</c>, locked, re-recorded without touching tables or rows, and continue cleanly
/// on both PostgreSQL and SQLite (086).
/// </summary>
public sealed class DataStatementReferenceUpgradeConformanceTests
{
    private const string InitMigration = """
        create module app;
        create entity app.Person {
          id: Int @primary;
        }
        create entity app.Task {
          id: Int @primary;
          title: String;
          boss: Person?;
        }
        """;

    private const string OldSeedMigration = """
        module app;
        insert Person p { p.id = 1; };
        insert Task t { t.id = 1; t.title = "initial"; t.boss = 1; };
        update Task t where t.boss == 1 set { t.title = "seeded"; };
        insert Task t { t.id = 2; t.title = "unassigned"; t.boss = null; };
        """;

    private const string AddNoteMigration = """
        module app;
        alter entity Task {
          add note: String?;
        }
        """;

    private const string SchemaWithNote = """
        module app

        entity Person {
          id: Int @primary
        }

        entity Task {
          id: Int @primary
          title: String
          boss: Person?
          note: String?
        }
        """;

    private const string SchemaWithDone = """
        module app

        entity Person {
          id: Int @primary
        }

        entity Task {
          id: Int @primary
          title: String
          boss: Person?
          note: String?
          done: Bool @default(false)
        }
        """;

    private static readonly Lazy<string> ConverterExecutable = new(BuildConverter);

    [Test]
    public async Task Old_applied_data_statement_writing_a_reference_converts_re_records_and_continues_on_postgresql()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        var folder = Directory.CreateTempSubdirectory("goodb-ref-upgrade-pg-");

        try
        {
            WriteOldFolder(folder.FullName);

            // Simulate the database state created by the older version that accepted `t.boss = 1` and `t.boss == 1`.
            var applier = new MigrationApplier(database.DataSource, AppliedDatabase.ToolVersion);
            var initMigration = LanguageMigrations
                .Directory(("init", InitMigration))
                .Sequence.Migrations[0];

            var oldSeedPrepared = AppliedDatabase.Prepared(
                2,
                "seed",
                OldSeedMigration,
                withoutTransaction: false,
                AppliedDatabase.Sql("INSERT INTO \"app\".\"person\" (\"id\") VALUES (1);"),
                AppliedDatabase.Sql(
                    "INSERT INTO \"app\".\"task\" (\"id\", \"title\", \"boss_id\") VALUES (1, 'initial', 1);"
                ),
                AppliedDatabase.Sql(
                    "UPDATE \"app\".\"task\" SET \"title\" = 'seeded' WHERE \"boss_id\" = 1;"
                ),
                AppliedDatabase.Sql(
                    "INSERT INTO \"app\".\"task\" (\"id\", \"title\", \"boss_id\") VALUES (2, 'unassigned', NULL);"
                )
            );

            var addNotePrepared = AppliedDatabase.Prepared(
                3,
                "add_note",
                AddNoteMigration,
                withoutTransaction: false,
                AppliedDatabase.Sql("ALTER TABLE \"app\".\"task\" ADD COLUMN \"note\" text;")
            );

            var initialApply = await applier.ApplyAsync(
                HandMadeMigrations.Of(
                    MigrationSequence.Of(
                        PostgreSqlMigrationDatabase.Instance,
                        [initMigration, oldSeedPrepared, addNotePrepared]
                    )
                )
            );

            await Assert.That(initialApply.Refusal).IsNull();

            await database.ExecuteAsync(
                "INSERT INTO \"app\".\"task\" (\"id\", \"title\", \"boss_id\", \"note\") VALUES (3, 'live', 1, 'kept')"
            );

            // The new engine refuses the old folder with ORM239 naming the part form (no parameter advice).
            var refusedRead = ReadableDirectory.Read(folder.FullName);

            await Assert.That(refusedRead.Directory).IsNull();

            var refErrors = refusedRead
                .Diagnostics.Where(x => x.IsError && x.Descriptor.Id == "ORM239")
                .Select(x => x.Message)
                .ToList();

            await Assert.That(refErrors.Any(x => x.Contains("t.boss.id = …"))).IsTrue();
            await Assert.That(refErrors.Any(x => x.Contains("t.boss.id"))).IsTrue();
            await Assert.That(refErrors.All(x => !x.Contains("parameter"))).IsTrue();

            var refusedCreate = new MigrationAuthor(new AuthoredDirectory(folder.FullName)).Create(
                new MigrationRequest(ProjectOf(SchemaWithDone), "add_done")
            );

            await Assert.That(refusedCreate.Written).IsNull();
            await Assert
                .That(refusedCreate.Diagnostics.Select(x => x.Descriptor.Id))
                .Contains("ORM239");

            // Run the actual converter on the folder.
            var (exitCode, output) = RunConverter(folder.FullName);

            await Assert.That(exitCode).IsEqualTo(0).Because(output);
            await Assert.That(output).Contains("the hash changed: run 'goodb migration lock'");

            var initAfter = File.ReadAllText(Path.Combine(folder.FullName, "0001_init.goml"));
            var seedAfter = File.ReadAllText(Path.Combine(folder.FullName, "0002_seed.goml"));
            var noteAfter = File.ReadAllText(Path.Combine(folder.FullName, "0003_add_note.goml"));

            await Assert.That(initAfter).IsEqualTo(InitMigration);
            await Assert.That(noteAfter).IsEqualTo(AddNoteMigration);
            await Assert.That(seedAfter).Contains("t.boss.id = 1");
            await Assert.That(seedAfter).Contains("t.boss.id == 1");
            await Assert.That(seedAfter).Contains("t.boss = null");

            // Refresh migrations.lock as documented.
            var lockResult = new LockRefresh(new AuthoredDirectory(folder.FullName)).Run();

            await Assert.That(lockResult.Diagnostics).IsEmpty();

            var readable = ReadableDirectory.Read(folder.FullName);

            await Assert.That(readable.Directory).IsNotNull();

            var prepared = PreparedDirectory.Of(
                readable.Directory!,
                PostgreSqlMigrationDatabase.Instance
            );

            // Hash mismatch is detected as ORM240 until re-recorded.
            var diverged = await new MigrationStatusReader(
                prepared.Directory,
                PostgreSqlMigrationDatabase.Instance
            ).ReadAsync(database.DataSource, ProjectOf(SchemaWithNote));

            await Assert.That(diverged.Standing).IsEqualTo(Standing.Diverged);
            await Assert.That(diverged.Divergences.Select(x => x.Code)).Contains("ORM240");
            await Assert
                .That((await applier.ApplyAsync(prepared)).Refusal?.Code)
                .IsEqualTo("ORM240");

            // Re-record from the last recorded migration back to the first converted one.
            var recorder = new MigrationRecorder(
                prepared,
                database.DataSource,
                AppliedDatabase.ToolVersion
            );

            await Assert.That((await recorder.ForgetAsync("0003_add_note")).Refusal).IsNull();
            await Assert.That((await recorder.ForgetAsync("0002_seed")).Refusal).IsNull();
            await Assert.That((await recorder.MarkAppliedAsync("0002_seed")).Refusal).IsNull();
            await Assert.That((await recorder.MarkAppliedAsync("0003_add_note")).Refusal).IsNull();

            var recovered = await new MigrationStatusReader(
                prepared.Directory,
                PostgreSqlMigrationDatabase.Instance
            ).ReadAsync(database.DataSource, ProjectOf(SchemaWithNote));

            await Assert.That(recovered.Standing).IsEqualTo(Standing.UpToDate);
            await Assert.That(recovered.Divergences).IsEmpty();
            await Assert.That(recovered.Pending).IsEmpty();
            await Assert.That(recovered.Drift).IsEmpty();

            // Create and apply a new migration on top of the converted folder.
            var created = new MigrationAuthor(new AuthoredDirectory(folder.FullName)).Create(
                new MigrationRequest(ProjectOf(SchemaWithDone), "add_done")
            );

            await Assert.That(created.HasErrors).IsFalse();
            await Assert.That(created.Written).IsNotNull();

            var extended = PreparedDirectory.Of(
                ReadableDirectory.Read(folder.FullName).Directory!,
                PostgreSqlMigrationDatabase.Instance
            );

            var nextApply = await applier.ApplyAsync(extended);

            await Assert.That(nextApply.Refusal).IsNull();
            await Assert.That(nextApply.Applied).IsEquivalentTo(["0004_add_done"]);

            var finalStatus = await new MigrationStatusReader(
                extended.Directory,
                PostgreSqlMigrationDatabase.Instance
            ).ReadAsync(database.DataSource, ProjectOf(SchemaWithDone));

            await Assert.That(finalStatus.Standing).IsEqualTo(Standing.UpToDate);
            await Assert.That(finalStatus.Drift).IsEmpty();

            var rows = await PostgresRowsAsync(
                database.ConnectionString,
                "SELECT id || '|' || title || '|' || COALESCE(boss_id::text, 'NULL') || '|' || COALESCE(note, 'NULL') || '|' || done::text FROM \"app\".\"task\" ORDER BY id"
            );

            await Assert
                .That(rows)
                .IsEquivalentTo([
                    "1|seeded|1|NULL|false",
                    "2|unassigned|NULL|NULL|false",
                    "3|live|1|kept|false",
                ]);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Test]
    public async Task Old_applied_data_statement_writing_a_reference_converts_re_records_and_continues_on_sqlite()
    {
        await using var database = SqliteAppliedDatabase.Create();
        var folder = Directory.CreateTempSubdirectory("goodb-ref-upgrade-sqlite-");

        try
        {
            WriteOldFolder(folder.FullName);

            // Simulate the database state created by the older version that accepted `t.boss = 1` and `t.boss == 1`.
            var applier = new MigrationApplier(
                database.DataSource,
                SqliteAppliedDatabase.ToolVersion
            );

            var initMigration = LanguageMigrations
                .SqliteDirectory(("init", InitMigration))
                .Sequence.Migrations[0];

            var oldSeedPrepared = SqlitePrepared(
                2,
                "seed",
                OldSeedMigration,
                new RunSql(SqlDialects.Sqlite, "INSERT INTO \"app.person\" (\"id\") VALUES (1);"),
                new RunSql(
                    SqlDialects.Sqlite,
                    "INSERT INTO \"app.task\" (\"id\", \"title\", \"boss_id\") VALUES (1, 'initial', 1);"
                ),
                new RunSql(
                    SqlDialects.Sqlite,
                    "UPDATE \"app.task\" SET \"title\" = 'seeded' WHERE \"boss_id\" = 1;"
                ),
                new RunSql(
                    SqlDialects.Sqlite,
                    "INSERT INTO \"app.task\" (\"id\", \"title\", \"boss_id\") VALUES (2, 'unassigned', NULL);"
                )
            );

            var addNotePrepared = SqlitePrepared(
                3,
                "add_note",
                AddNoteMigration,
                new RunSql(SqlDialects.Sqlite, "ALTER TABLE \"app.task\" ADD COLUMN \"note\" TEXT;")
            );

            var initialApply = await applier.ApplyAsync(
                HandMadeMigrations.Of(
                    MigrationSequence.Of(
                        SqliteMigrationDatabase.Instance,
                        [initMigration, oldSeedPrepared, addNotePrepared]
                    )
                )
            );

            await Assert.That(initialApply.Refusal).IsNull();

            await database.ExecuteAsync(
                "INSERT INTO \"app.task\" (\"id\", \"title\", \"boss_id\", \"note\") VALUES (3, 'live', 1, 'kept')"
            );

            // The new engine refuses the old folder with ORM239 naming the part form (no parameter advice).
            var refusedRead = ReadableDirectory.Read(folder.FullName);

            await Assert.That(refusedRead.Directory).IsNull();

            var refErrors = refusedRead
                .Diagnostics.Where(x => x.IsError && x.Descriptor.Id == "ORM239")
                .Select(x => x.Message)
                .ToList();

            await Assert.That(refErrors.Any(x => x.Contains("t.boss.id = …"))).IsTrue();
            await Assert.That(refErrors.Any(x => x.Contains("t.boss.id"))).IsTrue();
            await Assert.That(refErrors.All(x => !x.Contains("parameter"))).IsTrue();

            var refusedCreate = new MigrationAuthor(new AuthoredDirectory(folder.FullName)).Create(
                new MigrationRequest(ProjectOf(SchemaWithDone), "add_done")
            );

            await Assert.That(refusedCreate.Written).IsNull();
            await Assert
                .That(refusedCreate.Diagnostics.Select(x => x.Descriptor.Id))
                .Contains("ORM239");

            // Run the actual converter on the folder.
            var (exitCode, output) = RunConverter(folder.FullName);

            await Assert.That(exitCode).IsEqualTo(0).Because(output);
            await Assert.That(output).Contains("the hash changed: run 'goodb migration lock'");

            var initAfter = File.ReadAllText(Path.Combine(folder.FullName, "0001_init.goml"));
            var seedAfter = File.ReadAllText(Path.Combine(folder.FullName, "0002_seed.goml"));
            var noteAfter = File.ReadAllText(Path.Combine(folder.FullName, "0003_add_note.goml"));

            await Assert.That(initAfter).IsEqualTo(InitMigration);
            await Assert.That(noteAfter).IsEqualTo(AddNoteMigration);
            await Assert.That(seedAfter).Contains("t.boss.id = 1");
            await Assert.That(seedAfter).Contains("t.boss.id == 1");
            await Assert.That(seedAfter).Contains("t.boss = null");

            // Refresh migrations.lock as documented.
            var lockResult = new LockRefresh(new AuthoredDirectory(folder.FullName)).Run();

            await Assert.That(lockResult.Diagnostics).IsEmpty();

            var readable = ReadableDirectory.Read(folder.FullName);

            await Assert.That(readable.Directory).IsNotNull();

            var prepared = PreparedDirectory.Of(
                readable.Directory!,
                SqliteMigrationDatabase.Instance
            );

            // Hash mismatch is detected as ORM240 until re-recorded.
            var diverged = await new MigrationStatusReader(
                prepared.Directory,
                SqliteMigrationDatabase.Instance
            ).ReadAsync(database.DataSource, ProjectOf(SchemaWithNote));

            await Assert.That(diverged.Standing).IsEqualTo(Standing.Diverged);
            await Assert.That(diverged.Divergences.Select(x => x.Code)).Contains("ORM240");
            await Assert
                .That((await applier.ApplyAsync(prepared)).Refusal?.Code)
                .IsEqualTo("ORM240");

            // Re-record from the last recorded migration back to the first converted one.
            var recorder = new MigrationRecorder(
                prepared,
                database.DataSource,
                SqliteAppliedDatabase.ToolVersion
            );

            await Assert.That((await recorder.ForgetAsync("0003_add_note")).Refusal).IsNull();
            await Assert.That((await recorder.ForgetAsync("0002_seed")).Refusal).IsNull();
            await Assert.That((await recorder.MarkAppliedAsync("0002_seed")).Refusal).IsNull();
            await Assert.That((await recorder.MarkAppliedAsync("0003_add_note")).Refusal).IsNull();

            var recovered = await new MigrationStatusReader(
                prepared.Directory,
                SqliteMigrationDatabase.Instance
            ).ReadAsync(database.DataSource, ProjectOf(SchemaWithNote));

            await Assert.That(recovered.Standing).IsEqualTo(Standing.UpToDate);
            await Assert.That(recovered.Divergences).IsEmpty();
            await Assert.That(recovered.Pending).IsEmpty();
            await Assert.That(recovered.Drift).IsEmpty();

            // Create and apply a new migration on top of the converted folder.
            var created = new MigrationAuthor(new AuthoredDirectory(folder.FullName)).Create(
                new MigrationRequest(ProjectOf(SchemaWithDone), "add_done")
            );

            await Assert.That(created.HasErrors).IsFalse();
            await Assert.That(created.Written).IsNotNull();

            var extended = PreparedDirectory.Of(
                ReadableDirectory.Read(folder.FullName).Directory!,
                SqliteMigrationDatabase.Instance
            );

            var nextApply = await applier.ApplyAsync(extended);

            await Assert.That(nextApply.Refusal).IsNull();
            await Assert.That(nextApply.Applied).IsEquivalentTo(["0004_add_done"]);

            var finalStatus = await new MigrationStatusReader(
                extended.Directory,
                SqliteMigrationDatabase.Instance
            ).ReadAsync(database.DataSource, ProjectOf(SchemaWithDone));

            await Assert.That(finalStatus.Standing).IsEqualTo(Standing.UpToDate);
            await Assert.That(finalStatus.Drift).IsEmpty();

            var rows = await database.RowsAsync(
                "SELECT id || '|' || title || '|' || COALESCE(boss_id, 'NULL') || '|' || COALESCE(note, 'NULL') || '|' || done FROM \"app.task\" ORDER BY id"
            );

            await Assert
                .That(rows)
                .IsEquivalentTo([
                    "1|seeded|1|NULL|0",
                    "2|unassigned|NULL|NULL|0",
                    "3|live|1|kept|0",
                ]);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static void WriteOldFolder(string folder)
    {
        File.WriteAllText(Path.Combine(folder, "0001_init.goml"), InitMigration);
        File.WriteAllText(Path.Combine(folder, "0002_seed.goml"), OldSeedMigration);
        File.WriteAllText(Path.Combine(folder, "0003_add_note.goml"), AddNoteMigration);

        var lockText =
            "goodb-migrations 1 naming=snake_case\n"
            + $"init {MigrationHash.Of(InitMigration).Value} 1\n"
            + $"seed {MigrationHash.Of(OldSeedMigration).Value} 1\n"
            + $"add_note {MigrationHash.Of(AddNoteMigration).Value} 1\n";

        File.WriteAllText(Path.Combine(folder, "migrations.lock"), lockText);
    }

    private static PreparedMigration SqlitePrepared(
        int number,
        string name,
        string content,
        params DatabaseChange[] changes
    )
    {
        var label = $"{number:D4}_{name}";

        return PreparedMigration.From(
            MigrationFileName.From(label + MigrationFileName.Extension)!.Value,
            MigrationHash.Of(content),
            [
                .. changes.Select(
                    (x, i) => new SourcedChange(x, StatementSource.From($"{label}.goml({i + 2})"))
                ),
            ],
            SqliteChangeWriter.Instance,
            withoutTransaction: false
        );
    }

    private static IReadOnlyList<SchemaSource> ProjectOf(string schema) =>
        [new("app.goql", schema, "snake_case")];

    private static (int ExitCode, string Output) RunConverter(string targetPath)
    {
        var start = new ProcessStartInfo("dotnet", [ConverterExecutable.Value, targetPath])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        if (process.ExitCode is not (0 or 1))
        {
            throw new InvalidOperationException(output + error.GetAwaiter().GetResult());
        }

        return (process.ExitCode, output);
    }

    private static string BuildConverter()
    {
        var output = Path.Combine(AppContext.BaseDirectory, "convert-annotations");

        var start = new ProcessStartInfo(
            "dotnet",
            ["build", ConverterScript(), "--output", output, "--disable-build-servers"]
        )
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        var said = process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        return process.ExitCode == 0
            ? Path.Combine(output, "convert-annotations.dll")
            : throw new InvalidOperationException(said + error.GetAwaiter().GetResult());
    }

    private static string ConverterScript([CallerFilePath] string here = "") =>
        Path.GetFullPath(
            Path.Combine(
                Path.GetDirectoryName(here)!,
                "../../tooling/convert-annotations/convert-annotations.cs"
            )
        );

    private static async Task<List<string>> PostgresRowsAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();

        while (await reader.ReadAsync())
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }
}
