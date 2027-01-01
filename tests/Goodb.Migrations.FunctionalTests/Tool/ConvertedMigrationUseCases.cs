namespace Goodb.Migrations.FunctionalTests.Tool;

/// <summary><c>mark --converted</c>, as it is typed.</summary>
public sealed class ConvertedMigrationUseCases
{
    private const string File = "App/migrations/0001_init.goml";
    private const string Lock = "App/migrations/migrations.lock";

    private static async Task<ProcessRun> RunAsync(
        UserSolution solution,
        ToolDatabase database,
        params string[] command
    )
    {
        var run = await solution.GoodbAsync(
            "App",
            ["migration", .. command, "--connection", database.ConnectionString]
        );

        await Assert.That(run.ExitCode).IsEqualTo(0).Because(run.Transcript);

        return run;
    }

    private static async Task LockAsync(UserSolution solution)
    {
        solution.Write(Lock, "goodb-migrations 1 naming=snake_case\n");
        var run = await solution.GoodbAsync("App", ["migration", "lock"]);

        await Assert.That(run.ExitCode).IsEqualTo(0).Because(run.Transcript);
    }

    [Test]
    [Arguments(ToolDatabase.PostgreSql)]
    [Arguments(ToolDatabase.Sqlite)]
    public async Task A_converted_file_is_recorded_again_by_one_command(string provider)
    {
        using var solution = new UserSolution();
        await using var database = await ToolDatabase.CreateAsync(provider);

        const string Text =
            "create module app\n\ncreate entity Item {\n  id: Int @primary\n  name: String?\n}\n";

        solution.Write(File, Text);
        await LockAsync(solution);
        await RunAsync(solution, database, "apply");

        solution.Write(File, "// converted\n" + Text);
        await LockAsync(solution);

        var marked = await RunAsync(solution, database, "mark", "--converted");

        await Assert.That(marked.Output).Contains("Recorded with the new hash: 0001_init");

        var status = await RunAsync(solution, database, "status");

        await Assert.That(status.Output).Contains("State: UpToDate");
    }

    // The block of the converted file runs again on an empty database, which has to write no file.
    [Test]
    public async Task A_block_that_is_run_to_be_compared_attaches_no_file()
    {
        using var solution = new UserSolution();
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.Sqlite);
        var other = solution.PathOf("other.db");

        var text =
            "create module app\n\ncreate entity Item {\n  id: Int @primary\n  name: String?\n}\n";

        solution.Write(File, text);

        var second =
            $"sqlite::sql {{ ATTACH '{other}' AS other }}\n\n"
            + "module app\n\nalter entity Item {\n  add unique(name)\n}\n";

        const string SecondFile = "App/migrations/0002_attach.goml";
        solution.Write(SecondFile, second);
        await LockAsync(solution);
        await RunAsync(solution, database, "apply");
        System.IO.File.Delete(other);

        solution.Write(SecondFile, "// converted\n" + second);
        await LockAsync(solution);

        var marked = await solution.GoodbAsync(
            "App",
            ["migration", "mark", "--converted", "--connection", database.ConnectionString]
        );

        await Assert.That(marked.ExitCode).IsEqualTo(1).Because(marked.Transcript);
        await Assert.That(marked.Error).Contains("could not be run on an empty database");
        await Assert.That(System.IO.File.Exists(other)).IsFalse();
    }

    // The report of #408, with the SQL that an older version would have recorded of the view.
    [Test]
    [Arguments(ToolDatabase.PostgreSql)]
    [Arguments(ToolDatabase.Sqlite)]
    public async Task A_history_with_an_accepted_migration_is_as_one_that_this_version_applied(
        string provider
    )
    {
        const string Schema = """
            module shop

            entity Item {
              id: Int @primary
              price: Int
            }
            """;

        const string WithView =
            Schema + "\n\nview Listed {\n  from i in Item\n  select { i.id }\n}\n";

        const string WithRegion = WithView + "\nentity Region {\n  id: Int @primary\n}\n";
        const string Older = "SELECT 'goodb migration apply'";

        using var solution = new UserSolution();
        solution.AddProject("App", Schema);
        await using var database = await ToolDatabase.CreateAsync(provider);
        var run = new ProjectRun(solution, database);
        var history = database.IsSqlite ? "other_migration_history" : "other.migration_history";
        string[] files = ["0001_init.goml", "0002_listed.goml", "0003_region.goml"];

        string[] onDatabase =
        [
            "--connection",
            database.ConnectionString,
            "--history-schema",
            "other",
        ];

        await run.RunAsync("create", "--name", "init");
        run.Schema(WithView);
        await run.RunAsync("create", "--name", "listed");
        run.Schema(WithRegion);
        await run.RunAsync("create", "--name", "region");
        await run.RunAsync(["apply", .. onDatabase]);

        var recorded = await database.RowsAsync(
            $"SELECT name, sql FROM {history} ORDER BY position"
        );

        await database.ExecuteAsync(
            $"UPDATE {history} SET sql = '{Older.Replace("'", "''")};\n' || sql WHERE name = 'listed'"
        );

        await ConvertAsync();

        var refused = await run.GoodbAsync(["mark", "--converted", .. onDatabase]);

        await Assert.That(refused.ExitCode).IsEqualTo(1).Because(refused.Transcript);

        await Assert
            .That(refused.Error)
            .Contains("'goodb migration mark --converted --accept listed --history-schema other'")
            .Because(refused.Transcript);

        var marked = await run.RunAsync([
            "mark",
            "--converted",
            "--accept",
            "listed",
            .. onDatabase,
        ]);

        await Assert.That(marked.Output).Contains("0001_init, 0002_listed, 0003_region");
        await Assert.That(marked.Output).Contains(Older + "\n").Because(marked.Transcript);

        await Assert
            .That(marked.Output)
            .Contains("'goodb migration status --history-schema other'")
            .Because(marked.Transcript);

        await Assert
            .That(await database.RowsAsync($"SELECT name, sql FROM {history} ORDER BY position"))
            .IsEquivalentTo(recorded);

        // Another conversion needs no acceptance.
        await ConvertAsync();
        await run.RunAsync(["mark", "--converted", .. onDatabase]);

        var status = await run.RunAsync(["status", "--check", "--strict", .. onDatabase]);
        await Assert.That(status.Output).Contains("State: UpToDate").Because(status.Transcript);

        // Neither of them finds anything to do, nor anything wrong.
        await run.RunAsync("script", "--provider", provider, "--history-schema", "other");
        await run.RunAsync(["apply", .. onDatabase]);

        await run.RunAsync("rebase", "--move", "region");
        await run.RunAsync(["status", "--check", "--strict", .. onDatabase]);

        async Task ConvertAsync()
        {
            foreach (var file in files)
            {
                run.Write(file, "// converted\n" + run.Migration(file));
            }

            await run.RunAsync("lock");
        }
    }
}
