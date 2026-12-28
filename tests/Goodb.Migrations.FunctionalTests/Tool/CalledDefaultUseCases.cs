namespace Goodb.Migrations.FunctionalTests.Tool;

/// <summary>A data statement that leaves out a member whose default a function gives (specs/031).</summary>
[NotInParallel]
public sealed class CalledDefaultUseCases
{
    private const string Swapped = """
        module shop;

        function swapped(text: String, old: String, by: String): String = postgres::"pg_catalog.replace", sqlite::"replace";

        entity Plan {
          id: Int @primary;
          code: String @default(swapped("a-b", "-", "+"));
        }
        """;

    private const string OfPostgreSqlAlone = """
        module shop;

        function token(): String = postgres::"pg_catalog.version";

        entity Plan {
          id: Int @primary;
          code: String @default(token());
        }
        """;

    private const string OfTheApplication = """
        module shop;

        function token(): String = postgres::"public.app_token", sqlite::"app_token";

        entity Plan {
          id: Int @primary;
          code: String @default(token());
        }
        """;

    private const string Rows = """
        module shop;
        insert Plan p { p.id = 1 p.code = "own" }
        insert Plan p { p.id = 2 }
        """;

    [Test]
    [Arguments(ToolDatabase.PostgreSql)]
    [Arguments(ToolDatabase.Sqlite)]
    public async Task Apply_and_the_script_write_the_value_that_the_function_gives(string provider)
    {
        using var solution = new UserSolution();
        await using var applied = await ToolDatabase.CreateAsync(provider);
        await using var scripted = await ToolDatabase.CreateAsync(provider);
        var run = await WithRowsAsync(solution, applied, Swapped);

        await run.ApplyAsync();
        var script = await run.RunAsync("script", "--provider", provider);

        if (scripted.IsSqlite)
        {
            // The lines of the shell are not statements.
            await scripted.ExecuteAsync(
                string.Join('\n', script.Output.Split('\n').Where(x => !x.StartsWith('.')))
            );
        }
        else
        {
            await Assert
                .That(await scripted.RunWithPsqlAsync(script.Output))
                .DoesNotContain("ERROR");
        }

        await Assert.That(await PlansAsync(applied)).IsEqualTo("1|own,2|a+b");
        await Assert.That(await PlansAsync(scripted)).IsEqualTo("1|own,2|a+b");
    }

    [Test]
    public async Task A_function_without_a_name_on_SQLite_is_refused_before_the_first_migration_runs()
    {
        using var solution = new UserSolution();
        await using var database = await ToolDatabase.CreateAsync(ToolDatabase.Sqlite);
        var run = await WithRowsAsync(solution, database, OfPostgreSqlAlone);

        var apply = await run.GoodbAsync("apply", "--connection", database.ConnectionString);
        var script = await run.GoodbAsync("script", "--provider", ToolDatabase.Sqlite);

        const string said =
            "'code' has a default that calls 'token', which has no name for sqlite; assign 'code'";

        await Assert.That(apply.ExitCode).IsEqualTo(1).Because(apply.Transcript);
        await Assert.That(apply.Error).Contains(said).Because(apply.Transcript);
        await Assert.That(apply.Error).Contains("ORM243").And.Contains("Nothing was applied.");
        await Assert.That(script.ExitCode).IsEqualTo(1).Because(script.Transcript);
        await Assert.That(script.Error).Contains(said).Because(script.Transcript);

        // The table of the migration before is not there: nothing was applied.
        await Assert
            .That(
                await database.RowsAsync("SELECT name FROM sqlite_master WHERE name = 'shop.plan'")
            )
            .IsEmpty();
    }

    [Test]
    [Arguments(ToolDatabase.PostgreSql)]
    [Arguments(ToolDatabase.Sqlite)]
    public async Task A_function_that_is_not_in_the_database_leaves_nothing_of_the_migration(
        string provider
    )
    {
        using var solution = new UserSolution();
        await using var database = await ToolDatabase.CreateAsync(provider);

        if (!database.IsSqlite)
        {
            await database.ExecuteAsync(
                "CREATE FUNCTION public.app_token() RETURNS text LANGUAGE sql AS 'SELECT ''x'''"
            );
        }

        var run = await WithSchemaAsync(solution, database, OfTheApplication);
        await run.ApplyAsync();
        await AddRowsAsync(run);

        if (!database.IsSqlite)
        {
            await database.ExecuteAsync("DROP FUNCTION public.app_token() CASCADE");
        }

        var failed = await run.GoodbAsync("apply", "--connection", database.ConnectionString);

        await Assert.That(failed.ExitCode).IsEqualTo(1).Because(failed.Transcript);
        await Assert.That(failed.Error).Contains("ORM251").And.Contains("app_token");
        await Assert.That(await PlansAsync(database)).IsEqualTo(string.Empty);
    }

    // The migration of the schema, and after it one that writes the rows.
    private static async Task<ProjectRun> WithRowsAsync(
        UserSolution solution,
        ToolDatabase database,
        string schema
    )
    {
        var run = await WithSchemaAsync(solution, database, schema);
        await AddRowsAsync(run);

        return run;
    }

    private static async Task<ProjectRun> WithSchemaAsync(
        UserSolution solution,
        ToolDatabase database,
        string schema
    )
    {
        solution.AddProject("App", schema);
        var run = new ProjectRun(solution, database);
        await run.RunAsync("create", "--name", "create_plans");

        return run;
    }

    private static async Task AddRowsAsync(ProjectRun run)
    {
        await run.RunAsync("create", "--empty", "--name", "rows");
        run.Write("0002_rows.goml", Rows);
        await run.RunAsync("lock");
    }

    private static async Task<string> PlansAsync(ToolDatabase database) =>
        string.Join(
            ',',
            await database.RowsAsync(
                $"SELECT id, code FROM {database.Table("shop", "plan")} ORDER BY id"
            )
        );
}
