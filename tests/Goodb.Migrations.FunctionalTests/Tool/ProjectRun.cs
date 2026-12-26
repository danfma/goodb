namespace Goodb.Migrations.FunctionalTests.Tool;

/// <summary>
/// A project of a user and the database of one developer, with the tool run as the developer runs it: from the folder
/// of the project.
/// </summary>
public sealed class ProjectRun(UserSolution solution, ToolDatabase database)
{
    private const string Folder = "App";

    public ToolDatabase Database => database;

    public void Schema(string text) => solution.Write($"{Folder}/schema/app.goql", text);

    public string PathOfMigration(string file) => solution.PathOf(Folder, "migrations", file);

    public string Migration(string file) => File.ReadAllText(PathOfMigration(file));

    public void Edit(string file, string old, string replacement)
    {
        var text = Migration(file);

        if (!text.Contains(old, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"{file} does not hold '{old}':\n{text}");
        }

        File.WriteAllText(PathOfMigration(file), text.Replace(old, replacement));
    }

    public void Write(string file, string text) => File.WriteAllText(PathOfMigration(file), text);

    public Task<ProcessRun> GoodbAsync(params string[] arguments) =>
        solution.GoodbAsync(Folder, ["migration", .. arguments]);

    /// <summary>A command that has to end with 0.</summary>
    public async Task<ProcessRun> RunAsync(params string[] arguments)
    {
        var run = await GoodbAsync(arguments);
        await Assert.That(run.ExitCode).IsEqualTo(0).Because(run.Transcript);

        return run;
    }

    public Task<ProcessRun> ApplyAsync(params string[] options) =>
        RunAsync(["apply", "--connection", database.ConnectionString, .. options]);

    public Task<ProcessRun> StatusAsync(params string[] options) =>
        RunAsync(["status", "--connection", database.ConnectionString, .. options]);
}
