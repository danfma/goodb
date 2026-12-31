namespace Goodb.Migrations.FunctionalTests.Tool;

/// <summary>The tool installed from its package carries what it needs.</summary>
public sealed class InstalledToolUseCases
{
    [Test]
    public async Task Installed_from_a_local_package_it_reads_the_schema_of_a_project()
    {
        using var solution = new UserSolution();
        solution.AddProject("App", UserSolution.Tasks);
        var version = "1.0.0-test." + Guid.NewGuid().ToString("N");

        // Built in the folder of the test: the other tests run the tool that is in the repository meanwhile.
        await ProcessRun.RequireAsync(
            "dotnet",
            Repository.Root,
            "pack",
            Repository.Source("Goodb.Tool"),
            "-c",
            "Release",
            "-o",
            solution.PathOf("feed"),
            "--artifacts-path",
            solution.PathOf("artifacts"),
            $"-p:PackageVersion={version}"
        );

        // The feed is the only source, and the packages folder is empty.
        solution.Write(
            "nuget.config",
            """
            <configuration>
              <packageSources>
                <clear />
                <add key="local" value="feed" />
              </packageSources>
            </configuration>
            """
        );

        var installed = await ProcessRun.StartAsync(
            "dotnet",
            solution.Root,
            [
                "tool",
                "install",
                "goodb.tool",
                "--version",
                version,
                "--tool-path",
                solution.PathOf("tools"),
                "--configfile",
                solution.PathOf("nuget.config"),
                "--add-source",
                solution.PathOf("feed"),
            ],
            new Dictionary<string, string?> { ["NUGET_PACKAGES"] = solution.PathOf("packages") }
        );

        await Assert.That(installed.ExitCode).IsEqualTo(0).Because(installed.Transcript);
        File.Delete(solution.PathOf("nuget.config"));

        var run = await ProcessRun.StartAsync(
            solution.PathOf("tools", OperatingSystem.IsWindows() ? "goodb.exe" : "goodb"),
            solution.PathOf("App"),
            ["migration", "create", "--name", "init"],
            new Dictionary<string, string?>
            {
                ["DOTNET_ROOT"] = Environment.GetEnvironmentVariable("DOTNET_ROOT"),
            }
        );

        await Assert.That(run.ExitCode).IsEqualTo(0).Because(run.Transcript);

        await Assert
            .That(File.Exists(solution.PathOf("App", "migrations", "0001_init.goml")))
            .IsTrue();

        // The native library of SQLite comes with the package.
        var applied = await ProcessRun.StartAsync(
            solution.PathOf("tools", OperatingSystem.IsWindows() ? "goodb.exe" : "goodb"),
            solution.PathOf("App"),
            ["migration", "apply", "-c", "Data Source=installed.db"],
            new Dictionary<string, string?>
            {
                ["DOTNET_ROOT"] = Environment.GetEnvironmentVariable("DOTNET_ROOT"),
            }
        );

        await Assert.That(applied.ExitCode).IsEqualTo(0).Because(applied.Transcript);
        await Assert.That(applied.Output).Contains("Applied: 0001_init");
    }
}
