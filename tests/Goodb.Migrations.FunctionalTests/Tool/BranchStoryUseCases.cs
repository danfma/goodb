namespace Goodb.Migrations.FunctionalTests.Tool;

/// <summary>Story 3 of specs/031, "Two branches that meet", with the tool and a real Git repository.</summary>
[NotInParallel]
public sealed class BranchStoryUseCases
{
    private static string Customer(params string[] members) =>
        $$"""
            module shop;

            entity Customer {
              id: Int @primary;
            {{string.Concat(members.Select(x => $"  {x}: String?;\n"))}}}
            """;

    [Test]
    [Arguments(ToolDatabase.PostgreSql)]
    [Arguments(ToolDatabase.Sqlite)]
    public async Task Two_branches_that_meet(string provider)
    {
        using var solution = new UserSolution();
        solution.AddProject("App", Customer());
        await using var database = await ToolDatabase.CreateAsync(provider);
        await using var productionDatabase = await ToolDatabase.CreateAsync(provider);
        var davi = new ProjectRun(solution, database);
        var production = new ProjectRun(solution, productionDatabase);

        await StartBranchesAsync(solution, davi, "nickname", "mobile");

        var merge = await GitAsync(solution, "merge", "--no-edit", "main");
        await Assert.That(merge.ExitCode).IsNotEqualTo(0).Because(merge.Transcript);
        davi.Schema(Customer("mobile", "nickname"));

        var rebased = await davi.RunAsync("rebase", "--onto", "main");

        await Assert
            .That(rebased.Output)
            .Contains("0002_add_nickname is now 0003_add_nickname.")
            .Because(rebased.Transcript);

        await Assert
            .That(rebased.Output)
            .Contains("migrations.lock was written again. 3 migrations replay.");

        var pending = await davi.StatusAsync();
        await Assert.That(pending.Output).Contains("State: Pending").Because(pending.Transcript);
        await Assert.That(pending.Output).Contains("pending: 0002_add_mobile");

        var applied = await davi.ApplyAsync();
        await Assert.That(applied.Output).Contains("Applied: 0002_add_mobile");
        await Assert.That(applied.Output).DoesNotContain("add_nickname");

        var whole = await production.ApplyAsync();

        await Assert
            .That(whole.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            .IsEquivalentTo([
                "Applied: 0001_create_shop",
                "Applied: 0002_add_mobile",
                "Applied: 0003_add_nickname",
            ])
            .Because(whole.Transcript);

        var done = await davi.StatusAsync("--check");
        await Assert.That(done.Output).Contains("State: UpToDate").Because(done.Transcript);
    }

    [Test]
    public async Task Two_branches_that_added_one_member_are_told_and_nothing_changes()
    {
        using var solution = new UserSolution();
        solution.AddProject("App", Customer());
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.Sqlite);
        var davi = new ProjectRun(solution, database);

        await StartBranchesAsync(solution, davi, "phone", "phone", carlaName: "add_telephone");
        await GitAsync(solution, "merge", "--no-edit", "main");
        var before = davi.Migration("migrations.lock");

        var refused = await davi.GoodbAsync("rebase", "--onto", "main");

        await Assert.That(refused.ExitCode).IsEqualTo(1).Because(refused.Transcript);
        await Assert.That(refused.Error).Contains("ORM236").And.Contains("Nothing was changed.");
        await Assert.That(davi.Migration("migrations.lock")).IsEqualTo(before);
        await Assert.That(File.Exists(davi.PathOfMigration("0002_add_phone.goml"))).IsTrue();
    }

    // 'main' with what Carla created, and the branch of Davi, checked out, with what Davi did and applied.
    private static async Task StartBranchesAsync(
        UserSolution solution,
        ProjectRun davi,
        string davis,
        string carlas,
        string? carlaName = null
    )
    {
        solution.Write(".gitignore", "bin/\nobj/\n");
        await RequireGitAsync(solution, "init", "-q", "-b", "main");
        await RequireGitAsync(solution, "config", "user.name", "Test");
        await RequireGitAsync(solution, "config", "user.email", "test@example.invalid");
        await RequireGitAsync(solution, "config", "commit.gpgsign", "false");
        await RequireGitAsync(solution, "config", "core.autocrlf", "false");
        await RequireGitAsync(solution, "config", "core.hooksPath", "no-hooks");
        await davi.RunAsync("create", "--name", "create_shop");
        await CommitAsync(solution, "shop");
        await RequireGitAsync(solution, "switch", "-q", "-c", "davi");
        davi.Schema(Customer(davis));
        await davi.RunAsync("create", "--name", $"add_{davis}");
        await davi.ApplyAsync();
        await CommitAsync(solution, "davi");
        await RequireGitAsync(solution, "switch", "-q", "main");
        davi.Schema(Customer(carlas));
        await davi.RunAsync("create", "--name", carlaName ?? $"add_{carlas}");
        await CommitAsync(solution, "carla");
        await RequireGitAsync(solution, "switch", "-q", "davi");
    }

    private static async Task CommitAsync(UserSolution solution, string message)
    {
        await RequireGitAsync(solution, "add", "-A");
        await RequireGitAsync(solution, "commit", "-q", "-m", message);
    }

    private static Task RequireGitAsync(UserSolution solution, params string[] arguments) =>
        ProcessRun.RequireAsync("git", solution.Root, arguments);

    private static Task<ProcessRun> GitAsync(UserSolution solution, params string[] arguments) =>
        ProcessRun.StartAsync("git", solution.Root, arguments);
}
