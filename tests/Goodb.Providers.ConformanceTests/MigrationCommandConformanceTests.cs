using Goodb.Abstractions.Migrations;
using Goodb.Abstractions.Providers;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Files;
using Goodb.Migrations.Recording;
using Goodb.Migrations.Status;
using Goodb.Migrations.Translation;
using Goodb.Provider.PostgreSql;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>031, piece G: the order of a database, <c>status</c>, <c>baseline</c>, <c>mark</c> and <c>script</c>.</summary>
public sealed class MigrationCommandConformanceTests
{
    private const string Base =
        "create module app; create entity app.C { id: Int @primary; x: Int? }";

    private const string Tidy = "alter entity app.C { drop x }";
    private const string AddX = "alter entity app.C { add x: String? }";
    private const string AddA = "alter entity app.C { add a: Int? }";
    private const string AddB = "alter entity app.C { add b: Int? }";
    private const string Run = "postgres::sql { SELECT 1 }";

    private const string Schema = "module app; entity C { id: Int @primary; x: Int? }";

    [Test]
    public async Task An_order_of_a_database_that_does_not_replay_runs_nothing()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        var applier = new MigrationApplier(database.DataSource, "1");

        await applier.ApplyAsync(
            Directory(("base", Base), ("add_x", "alter entity app.C { add y: Int? }"))
        );

        // After a rebase, 'free_y' comes before it, and makes the room that it needs.
        var rebased = Directory(
            ("base", Base),
            ("free_y", "alter entity app.C { rename x to y }\nalter entity app.C { drop y }"),
            ("add_x", "alter entity app.C { add y: Int? }")
        );

        var report = await applier.ApplyAsync(rebased, allowDestructive: true);

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM242");
        await Assert.That(report.Refusal!.Message).Contains("add_x before free_y");
        await Assert.That(report.Refusal.Message).Contains("If it does not have what free_y does");
        await Assert.That(report.Applied).IsEmpty();

        var status = await new MigrationStatusReader(
            rebased.Directory,
            PostgreSqlMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, null);

        await Assert.That(status.Standing).IsEqualTo(Standing.Pending | Standing.Diverged);
        await Assert.That(status.Divergences[0].Code).IsEqualTo("ORM242");
    }

    [Test]
    [Arguments(Run)]
    [Arguments("insert C c { c.id = 1 }")]
    public async Task What_writes_rows_in_another_order_than_the_files_is_warned_about(
        string writes
    )
    {
        await using var database = await AppliedDatabase.CreateAsync();

        var applier = new MigrationApplier(database.DataSource, "1");

        await applier.ApplyAsync(Directory(("base", Base), ("add_b", AddB)));

        var rebased = Directory(("base", Base), ("add_a", $"{AddA}\n{writes}"), ("add_b", AddB));

        var warnings = new List<string>();
        var report = await applier.ApplyAsync(rebased, onWarning: warnings.Add);

        await Assert.That(report.Refusal).IsNull();
        await Assert.That(report.Applied).IsEquivalentTo(["0002_add_a"]);
        await Assert.That(warnings).Count().IsEqualTo(1);
        await Assert.That(warnings[0]).Contains("0002_add_a has 'sql' or data statements");
    }

    [Test]
    public async Task A_migration_without_sql_for_postgresql_is_refused_in_its_turn()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        var directory = Directory(
            ("base", Base),
            (
                "only_sqlite",
                "declare { alter entity app.C { add a: Int? } } run { sqlite::sql { SELECT 1 } }"
            )
        );

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(directory);

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM243");
        await Assert.That(report.Applied).IsEquivalentTo(["0001_base"]);

        await Assert
            .That(MigrationScript.Write(directory.Sequence, "1").Refusal?.Code)
            .IsEqualTo("ORM243");
    }

    [Test]
    public async Task A_block_for_sqlite_alone_is_said_not_to_run()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        var directory = Directory(("base", Base), ("other", "sqlite::sql { SELECT 1 }"));

        var warnings = new List<string>();

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            directory,
            onWarning: warnings.Add
        );

        await Assert.That(report.Refusal).IsNull();
        await Assert.That(warnings).Count().IsEqualTo(1);
    }

    // A warning may say why a later migration fails, so it does not wait for the end of the run.
    [Test]
    public async Task Warnings_are_told_before_the_first_migration_runs()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        using var cancellation = new CancellationTokenSource();
        var directory = Directory(("base", Base), ("other", "sqlite::sql { SELECT 1 }"));
        var told = new List<string>();

        await Assert
            .That(async () =>
                await new MigrationApplier(database.DataSource, "1").ApplyAsync(
                    directory,
                    onApplied: (x, _) =>
                    {
                        told.Add(x);
                        cancellation.Cancel();
                    },
                    onWarning: _ => told.Add("warning"),
                    cancellationToken: cancellation.Token
                )
            )
            .Throws<OperationCanceledException>();

        await Assert.That(string.Join(", ", told)).IsEqualTo("warning, 0001_base");
    }

    [Test]
    public async Task Status_creates_nothing_and_tells_what_is_pending()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        var reader = new MigrationStatusReader(
            Directory(("base", Base), ("add_a", AddA)).Directory,
            PostgreSqlMigrationDatabase.Instance
        );

        var status = await reader.ReadAsync(database.DataSource, null);

        await Assert.That(status.Standing).IsEqualTo(Standing.Pending);
        await Assert.That(status.Pending).IsEquivalentTo(["0001_base", "0002_add_a"]);
        await Assert.That(status.IsDriftLookedAt).IsFalse();

        await Assert
            .That(await CountOfSchemasAsync(database.ConnectionString, "goodb"))
            .IsEqualTo(0);
    }

    [Test]
    public async Task Status_answers_while_an_apply_holds_the_lock()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        var directory = Directory(("base", Base));

        await new MigrationApplier(database.DataSource, "1").ApplyAsync(directory);

        await using var held = await PostgreSqlRunLock.TakeAsync(database.DataSource, default);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        var status = await new MigrationStatusReader(
            directory.Directory,
            PostgreSqlMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, null, limit.Token);

        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
    }

    [Test]
    public async Task Status_tells_each_of_what_holds()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        await new MigrationApplier(database.DataSource, "1").ApplyAsync(Directory(("base", Base)));

        // The applied file was changed, one more is pending, and the project has neither change.
        var changed = Directory(
            ("base", "create module app; create entity app.C { id: Int @primary; x: Long? }"),
            ("add_a", AddA),
            ("keep_x", "alter entity app.C { keep x }")
        );

        var status = await new MigrationStatusReader(
            changed.Directory,
            PostgreSqlMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, ProjectOf(Schema));

        await Assert
            .That(status.Standing)
            .IsEqualTo(Standing.Pending | Standing.Drift | Standing.Diverged);

        await Assert.That(status.Divergences[0].Code).IsEqualTo("ORM240");
        await Assert
            .That(status.Drift.Any(x => x.Trim().StartsWith("keep a ", StringComparison.Ordinal)))
            .IsTrue();
        await Assert.That(status.Kept).Count().IsEqualTo(1);
    }

    [Test]
    public async Task A_project_with_the_schema_of_the_files_has_no_drift()
    {
        var status = await new MigrationStatusReader(
            Directory(("base", Base)).Directory,
            PostgreSqlMigrationDatabase.Instance
        ).ReadAsync(null, ProjectOf(Schema));

        await Assert.That(string.Join('\n', status.Drift)).IsEqualTo(string.Empty);
        await Assert.That(status.IsDriftLookedAt).IsTrue();
        await Assert.That(status.IsDatabaseLookedAt).IsFalse();
    }

    // The table has that name already, and 'create' writes the annotation all the same.
    [Test]
    public async Task Status_tells_drift_where_create_would_write_and_no_table_changes()
    {
        var project = ProjectOf("module app; @table(\"c\") entity C { id: Int @primary; x: Int? }");

        var status = await new MigrationStatusReader(
            Directory(("base", Base)).Directory,
            PostgreSqlMigrationDatabase.Instance
        ).ReadAsync(null, project);

        await Assert.That(status.Standing).IsEqualTo(Standing.Drift);
        await Assert.That(string.Join('\n', status.Drift)).Contains("alter @table(\"c\")");
    }

    [Test]
    public async Task A_baseline_records_what_a_database_has_and_runs_nothing()
    {
        var directory = Directory(("base", Base), ("add_a", AddA));

        await using var created = await CreatedAsync(
            Directory(("base", Base)).InFileOrder.Replay.Final
        );

        await using var source = GoodbPostgres.CreateDataSource(created.ConnectionString);

        var recorder = new MigrationRecorder(directory, source, "1");

        var report = await recorder.BaselineAsync();

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(report.Migrations).IsEquivalentTo(["0001_base"]);
        await Assert.That((await recorder.BaselineAsync()).Refusal?.Code).IsEqualTo("ORM250");

        var applied = await new MigrationApplier(source, "1").ApplyAsync(directory);

        await Assert.That(applied.Applied).IsEquivalentTo(["0002_add_a"]);
    }

    [Test]
    public async Task A_baseline_over_a_database_that_lacks_a_column_records_nothing()
    {
        var directory = Directory(("base", Base), ("add_a", AddA));

        await using var created = await CreatedAsync(
            Directory(("base", Base)).InFileOrder.Replay.Final
        );

        await using var source = GoodbPostgres.CreateDataSource(created.ConnectionString);

        var report = await new MigrationRecorder(directory, source, "1").BaselineAsync(through: 2);

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM250");
        await Assert.That(report.Refusal!.Message).Contains("column \"a\" of \"app\".\"c\"");

        await Assert
            .That(await CountOfSchemasAsync(created.ConnectionString, "goodb"))
            .IsEqualTo(0);
    }

    [Test]
    public async Task A_mark_records_and_forgets_without_running()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        var directory = Directory(("base", Base), ("add_a", AddA));

        var recorder = new MigrationRecorder(directory, database.DataSource, "1");

        var reader = new MigrationStatusReader(
            directory.Directory,
            PostgreSqlMigrationDatabase.Instance
        );

        await Assert.That((await recorder.MarkAppliedAsync("1")).Refusal).IsNull();
        await Assert
            .That((await recorder.MarkAppliedAsync("base")).Refusal?.Code)
            .IsEqualTo("ORM250");

        var marked = await reader.ReadAsync(database.DataSource, null);

        await Assert.That(marked.Pending).IsEquivalentTo(["0002_add_a"]);
        await Assert.That((await recorder.ForgetAsync("0001_base")).Refusal).IsNull();
        await Assert.That((await recorder.ForgetAsync("base")).Refusal?.Code).IsEqualTo("ORM250");

        // A record whose file is gone is forgotten by its name.
        await recorder.MarkAppliedAsync("base");
        await Assert.That((await recorder.MarkAppliedAsync("add_a")).Refusal).IsNull();

        var without = new MigrationRecorder(Directory(("base", Base)), database.DataSource, "1");

        await Assert.That((await without.ForgetAsync("add_a")).Refusal).IsNull();
    }

    [Test]
    public async Task A_forget_that_leaves_a_history_that_does_not_replay_changes_nothing()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        var directory = Directory(("base", Base), ("add_a", AddA), ("add_b", AddB));
        await new MigrationApplier(database.DataSource, "1").ApplyAsync(directory);
        var recorder = new MigrationRecorder(directory, database.DataSource, "1");
        var before = await database.RecordedAsync();

        var refused = await recorder.ForgetAsync("base");

        await Assert.That(refused.Refusal?.Code).IsEqualTo("ORM250");

        await Assert
            .That(refused.Refusal!.Message)
            .Contains("from the last one back: add_b, add_a; then base.");

        await Assert.That(await database.RecordedAsync()).IsEquivalentTo(before);

        // 'add_b' does not need 'add_a'.
        await Assert.That((await recorder.ForgetAsync("add_a")).Refusal).IsNull();
        await Assert.That((await database.RecordedAsync()).Count).IsEqualTo(2);
    }

    [Test]
    public async Task A_record_without_its_file_hides_no_later_one()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        var all = Directory(("base", Base), ("add_a", AddA), ("add_b", AddB));
        await new MigrationApplier(database.DataSource, "1").ApplyAsync(all);

        var without = new MigrationRecorder(
            Directory(("base", Base), ("add_a", AddA)),
            database.DataSource,
            "1"
        );

        var refused = await without.ForgetAsync("base");

        await Assert.That(refused.Refusal?.Code).IsEqualTo("ORM250");
        await Assert.That(refused.Refusal!.Message).Contains("restore the files of add_b");
        await Assert.That((await without.ForgetAsync("add_b")).Refusal).IsNull();
    }

    [Test]
    public async Task A_record_without_its_file_is_forgotten_also_from_a_history_that_does_not_replay()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        var all = Directory(("base", Base), ("add_a", AddA), ("add_b", AddB));
        await new MigrationApplier(database.DataSource, "1").ApplyAsync(all);
        await database.ExecuteAsync("DELETE FROM goodb.migration_history WHERE name = 'base'");

        var without = new MigrationRecorder(
            Directory(("base", Base), ("add_b", AddB)),
            database.DataSource,
            "1"
        );

        await Assert.That((await without.ForgetAsync("add_a")).Refusal).IsNull();
    }

    [Test]
    public async Task A_history_that_lost_a_record_is_told_how_to_record_again()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        var directory = Directory(("base", Base), ("add_a", AddA), ("add_b", AddB));
        var applier = new MigrationApplier(database.DataSource, "1");
        await applier.ApplyAsync(directory);
        var withMore = Directory(("base", Base), ("add_a", AddA), ("add_b", AddB), ("tidy", Tidy));
        await database.ExecuteAsync("DELETE FROM goodb.migration_history WHERE name = 'base'");

        var report = await applier.ApplyAsync(withMore);

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM242");
        await Assert.That(report.Refusal!.Message).Contains("from the last record back to add_a");
        await Assert.That(report.Refusal.Message).DoesNotContain("Create the database again");

        var recorder = new MigrationRecorder(directory, database.DataSource, "1");

        await Assert.That((await recorder.ForgetAsync("add_b")).Refusal).IsNull();
        await Assert.That((await recorder.ForgetAsync("add_a")).Refusal).IsNull();

        foreach (var name in new[] { "base", "add_a", "add_b" })
        {
            await Assert.That((await recorder.MarkAppliedAsync(name)).Refusal).IsNull();
        }

        await Assert
            .That((await applier.ApplyAsync(withMore, allowDestructive: true)).Refusal)
            .IsNull();
    }

    [Test]
    public async Task A_mark_is_refused_where_the_history_would_not_replay()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        var directory = Directory(("base", Base), ("add_a", AddA), ("add_b", AddB));

        var recorder = new MigrationRecorder(directory, database.DataSource, "1");

        var early = await recorder.MarkAppliedAsync("add_a");

        await Assert.That(early.Refusal?.Code).IsEqualTo("ORM250");
        await Assert.That(early.Refusal!.Message).Contains("0002_add_a cannot come next");

        await Assert
            .That(early.Refusal!.Message)
            .Contains("'goodb migration script --provider postgres --from 1 --to 1'");

        // 'add_b' does not need 'add_a', so the history may have it first.
        await Assert.That((await recorder.MarkAppliedAsync("base")).Refusal).IsNull();
        await Assert.That((await recorder.MarkAppliedAsync("add_b")).Refusal).IsNull();
        await Assert.That((await recorder.MarkAppliedAsync("add_a")).Refusal).IsNull();

        var status = await new MigrationStatusReader(
            directory.Directory,
            PostgreSqlMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, null);

        // 'mark' looks at no table, so that the database has none is true, and is told.
        await Assert.That(status.Divergences.Select(x => x.Code)).IsEquivalentTo(["ORM665"]);
        await Assert.That(status.Pending).IsEmpty();
    }

    // What is recorded is left out of the ranges, and a drop, another history and another folder are asked for.
    [Test]
    public async Task The_script_that_a_refused_mark_asks_for_is_of_what_is_missing()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        var directory = Directory(
            "create module app; create entity A { id: Int @primary; old: Int? }",
            "alter entity app.A { drop old }",
            "create entity app.B { id: Int @primary }",
            "alter entity app.B { add n: Int? }",
            "alter entity app.B { rename n to m }"
        );

        var recorder = new MigrationRecorder(
            directory,
            database.DataSource,
            "1",
            HistorySchema.From("tracked"),
            "db/the migrations"
        );

        await Assert.That((await recorder.MarkAppliedAsync("1")).Refusal).IsNull();
        await Assert.That((await recorder.MarkAppliedAsync("3")).Refusal).IsNull();

        var refused = await recorder.MarkAppliedAsync("5");

        await Assert
            .That(refused.Refusal?.Message)
            .Contains(
                "'goodb migration script --provider postgres --from 2 --to 2 --allow-destructive "
                    + "--history-schema tracked --migrations-dir \"db/the migrations\"' and "
                    + "'goodb migration script --provider postgres --from 4 --to 4 "
                    + "--history-schema tracked --migrations-dir \"db/the migrations\"'"
            );
    }

    [Test]
    public async Task Status_reads_a_directory_with_a_todo_which_nothing_else_runs_or_records()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        var reading = ReadableDirectory.From(
            Files([Base, "alter entity app.C { add a: Int = todo }"])
        );

        var directory = PreparedDirectory.Of(
            reading.Directory!,
            PostgreSqlMigrationDatabase.Instance
        );

        var status = await new MigrationStatusReader(
            directory.Directory,
            PostgreSqlMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, ProjectOf(Schema));

        var applied = await new MigrationApplier(database.DataSource, "1").ApplyAsync(directory);

        var marked = await new MigrationRecorder(
            directory,
            database.DataSource,
            "1"
        ).MarkAppliedAsync("1");

        await Assert.That(reading.Diagnostics.Select(x => x.Descriptor.Id)).Contains("ORM237");
        await Assert.That(status.Pending).Count().IsEqualTo(2);
        // 'create' writes nothing over a 'todo', so there is no drift to tell, only why it was not looked at.
        await Assert.That(status.IsDriftLookedAt).IsFalse();
        await Assert.That(status.Drift).IsEmpty();
        await Assert.That(status.ProjectProblems.Select(x => x.Descriptor.Id)).Contains("ORM237");
        await Assert.That(applied.Refusal?.Code).IsEqualTo("ORM237");
        await Assert.That(applied.Applied).IsEmpty();
        await Assert.That(marked.Refusal?.Code).IsEqualTo("ORM237");

        await Assert
            .That(MigrationScript.Write(directory.Sequence, "1").Refusal?.Code)
            .IsEqualTo("ORM237");
    }

    [Test]
    public async Task A_todo_is_not_told_as_an_order_that_the_database_cannot_have()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        var applier = new MigrationApplier(database.DataSource, "1");

        await applier.ApplyAsync(Directory(("base", Base), ("add_b", AddB)));

        // The same files after a rebase put another before the one that the database has, with a 'todo' after them.
        var directory = Directory(
            ("base", Base),
            ("add_a", AddA),
            ("add_b", AddB),
            ("undecided", "alter entity app.C { add d: Int = todo }")
        );

        var status = await new MigrationStatusReader(
            directory.Directory,
            PostgreSqlMigrationDatabase.Instance
        ).ReadAsync(database.DataSource, null);

        var applied = await applier.ApplyAsync(directory);

        await Assert.That(status.Divergences).IsEmpty();
        await Assert.That(applied.Refusal?.Code).IsEqualTo("ORM237");
    }

    [Test]
    public async Task Neither_baseline_nor_mark_records_what_names_the_schema_of_the_history()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        var recorder = new MigrationRecorder(
            Directory(("base", Base)),
            database.DataSource,
            "1",
            HistorySchema.From("app")
        );

        var marked = await recorder.MarkAppliedAsync("1");
        var baseline = await recorder.BaselineAsync();

        await Assert.That(marked.Refusal?.Code).IsEqualTo("ORM236");
        await Assert.That(baseline.Refusal?.Code).IsEqualTo("ORM236");
    }

    private static IReadOnlyList<SchemaSource> ProjectOf(string schema) =>
        [new("app.goql", schema, "snake_case")];

    [Test]
    public async Task Files_with_a_byte_order_mark_are_applied_from_a_directory()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        var directory = System.IO.Directory.CreateTempSubdirectory("goodb-mark-");

        try
        {
            foreach (var file in Named(("base", Base)))
            {
                await System.IO.File.WriteAllTextAsync(
                    System.IO.Path.Combine(
                        directory.FullName,
                        System.IO.Path.GetFileName(file.Path)
                    ),
                    file.Text,
                    new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true)
                );
            }

            var read = PreparedDirectory.Of(
                ReadableDirectory.Read(directory.FullName).Directory!,
                PostgreSqlMigrationDatabase.Instance
            );

            var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(read);

            await Assert.That(report.Refusal).IsNull();
            await Assert.That(report.Applied).Count().IsEqualTo(1);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static async Task<long> CountOfSchemasAsync(string connectionString, string name)
    {
        await using var connection = new Npgsql.NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT count(*) FROM pg_namespace WHERE nspname = '{name}'";

        return (long)(await command.ExecuteScalarAsync())!;
    }
}
