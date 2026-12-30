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

    // What 'apply' ran attached a file; the comparison runs the block on an empty database, which attaches none.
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
}
