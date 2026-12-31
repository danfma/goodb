using System.Diagnostics;

namespace Goodb.Migrations.FunctionalTests.Tool;

/// <summary>
/// The packages of a project were updated, and what an earlier build left is read with <c>--no-build</c> (#228).
/// </summary>
public sealed class OlderBinaryUseCases
{
    private const string Earlier = "0.1.0-alpha.0";

    private const string Calendar = """
        module agenda

        entity Event {
          id: Int @primary
          name: String
        }
        """;

    // What a module initializer of an older version may ask for, and the version of the tool does not have.
    private const string CallsWhatIsGone = """
        internal static class Start
        {
            [System.Runtime.CompilerServices.ModuleInitializer]
            internal static void Run() => Goodb.Abstractions.Gone.Call();
        }
        """;

    private static readonly string Current = FileVersionInfo
        .GetVersionInfo(Repository.AbstractionsAssembly)
        .ProductVersion!.Split('+')[0];

    [Test]
    [Arguments("create")]
    [Arguments("status")]
    public async Task A_project_built_before_its_packages_were_updated_has_to_be_built_again(
        string command
    )
    {
        using var solution = await SolutionWithBothVersionsAsync();
        AddProject(solution, "App", UserSolution.Tasks);
        solution.Write("App/Start.cs", CallsWhatIsGone);
        await BuildAsync(solution, "App");

        UseVersion(solution, Current);
        await ProcessRun.RequireAsync("dotnet", solution.PathOf("App"), "restore");

        var stale = await solution.GoodbAsync("App", "migration", command, "--no-build");

        await Assert.That(stale.ExitCode).IsNotEqualTo(0).Because(stale.Transcript);

        await Assert
            .That(stale.Error)
            .Contains($"'App' was built with Goodb.Abstractions {Earlier}")
            .Because(stale.Transcript);

        await Assert.That(stale.Error).Contains($"this tool has {Current}");
        await Assert.That(stale.Error).Contains("Build it again");
        await Assert.That(stale.Error).DoesNotContain("TypeLoadException");

        // What the message asks for is enough.
        File.Delete(solution.PathOf("App", "Start.cs"));
        await BuildAsync(solution, "App");
        var built = await solution.GoodbAsync("App", "migration", "create", "--no-build");

        await Assert.That(built.ExitCode).IsEqualTo(0).Because(built.Transcript);
    }

    [Test]
    public async Task A_referenced_project_that_is_older_is_named()
    {
        using var solution = await SolutionWithBothVersionsAsync();
        AddProject(solution, "Entities", Calendar, executable: false);
        AddProject(solution, "App", UserSolution.Tasks, references: ["Entities"]);
        solution.Write("Entities/Start.cs", CallsWhatIsGone);
        await BuildAsync(solution, "Entities");

        UseVersion(solution, Current);
        await BuildAsync(solution, "App", "--no-dependencies");

        var stale = await solution.GoodbAsync("App", "migration", "create", "--no-build");

        await Assert.That(stale.ExitCode).IsNotEqualTo(0).Because(stale.Transcript);

        await Assert
            .That(stale.Error)
            .Contains($"'Entities' was built with Goodb.Abstractions {Earlier}")
            .Because(stale.Transcript);

        await Assert.That(stale.Error).Contains("Build it again");
        await Assert.That(stale.Error).Contains("TypeLoadException");

        // JSON that is no manifest does not hide the failure.
        var manifest = Directory
            .GetFiles(
                solution.PathOf("Entities", "bin"),
                "*.deps.json",
                SearchOption.AllDirectories
            )
            .Single();

        await File.WriteAllTextAsync(manifest, "[]");
        var unknown = await solution.GoodbAsync("App", "migration", "create", "--no-build");

        await Assert.That(unknown.Error).Contains("TypeLoadException").Because(unknown.Transcript);

        await Assert.That(unknown.Error).Contains("may have been built with another version");
    }

    [Test]
    [Arguments("Goodb.Abstractions.Gone", "TypeLoadException")]
    [Arguments("Goodb.Abstractions.Mapping.DecimalPlaces", "MissingMethodException")]
    public async Task Without_a_manifest_the_failure_says_what_may_be_wrong(
        string type,
        string failure
    )
    {
        using var solution = await SolutionWithBothVersionsAsync();
        AddProject(solution, "App", UserSolution.Tasks);

        solution.Write(
            "App/Start.cs",
            CallsWhatIsGone.Replace("Goodb.Abstractions.Gone", type, StringComparison.Ordinal)
        );

        await BuildAsync(solution, "App", "-p:GenerateDependencyFile=false");

        UseVersion(solution, Current);
        await ProcessRun.RequireAsync("dotnet", solution.PathOf("App"), "restore");

        var stale = await solution.GoodbAsync("App", "migration", "create", "--no-build");

        await Assert.That(stale.ExitCode).IsNotEqualTo(0).Because(stale.Transcript);
        await Assert.That(stale.Error).Contains(failure).Because(stale.Transcript);

        await Assert
            .That(stale.Error)
            .Contains("may have been built with another version of Goodb");

        await Assert.That(stale.Error).Contains(Current);
    }

    // A feed with Goodb.Abstractions as it is, and with an earlier version that has a type and a method more. The numbers
    // of both assemblies are the same, as in two previews.
    private static async Task<UserSolution> SolutionWithBothVersionsAsync()
    {
        var solution = new UserSolution();
        var sources = Path.GetDirectoryName(Repository.Source("Goodb.Abstractions"))!;
        var kept = Path.Combine(sources, "Mapping", "DecimalPlaces.cs");

        solution.Write(
            "Abstractions/Goodb.Abstractions.csproj",
            $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <LangVersion>14</LangVersion>
                <Nullable>enable</Nullable>
                <ImplicitUsings>enable</ImplicitUsings>
              </PropertyGroup>
              <ItemGroup>
                <Compile Include="{sources}/**/*.cs" Exclude="{sources}/bin/**;{sources}/obj/**" />
                <Compile Remove="Earlier/**" />
              </ItemGroup>
              <ItemGroup Condition="'$(Version)' == '{Earlier}'">
                <Compile Remove="{kept}" />
                <Compile Include="Earlier/*.cs" />
              </ItemGroup>
            </Project>
            """
        );

        solution.Write(
            "Abstractions/Earlier/Gone.cs",
            """
            namespace Goodb.Abstractions;

            public static class Gone
            {
                public static void Call() { }
            }
            """
        );

        const string opening = "public static class DecimalPlaces\n{";
        var source = await File.ReadAllTextAsync(kept);

        solution.Write(
            "Abstractions/Earlier/DecimalPlaces.cs",
            source.Replace(
                opening,
                opening + "\npublic static void Call() { }",
                StringComparison.Ordinal
            )
        );

        foreach (var version in new[] { Earlier, Current })
        {
            await ProcessRun.RequireAsync(
                "dotnet",
                solution.PathOf("Abstractions"),
                "pack",
                $"-p:Version={version}",
                "-o",
                solution.PathOf("feed")
            );
        }

        // The published package of the same version never stands in for the one of the sources.
        solution.Write(
            "nuget.config",
            """
            <configuration>
              <packageSources>
                <clear />
                <add key="local" value="feed" />
                <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
              </packageSources>
              <packageSourceMapping>
                <packageSource key="local"><package pattern="Goodb.*" /></packageSource>
                <packageSource key="nuget.org"><package pattern="*" /></packageSource>
              </packageSourceMapping>
            </configuration>
            """
        );

        UseVersion(solution, Earlier);

        return solution;
    }

    // Its own packages folder, so that these packages do not stand in for the true ones elsewhere.
    private static void UseVersion(UserSolution solution, string version) =>
        solution.Write(
            "Directory.Build.props",
            $"""
            <Project>
              <PropertyGroup>
                <GoodbVersion>{version}</GoodbVersion>
                <RestorePackagesPath>$(MSBuildThisFileDirectory)packages</RestorePackagesPath>
              </PropertyGroup>
            </Project>
            """
        );

    private static void AddProject(
        UserSolution solution,
        string name,
        string schema,
        bool executable = true,
        IReadOnlyList<string>? references = null
    )
    {
        solution.AddProject(name, schema, executable, references: references);
        var file = solution.PathOf(name, $"{name}.csproj");

        File.WriteAllText(
            file,
            File.ReadAllText(file)
                .Replace(
                    $"<Reference Include=\"{Repository.AbstractionsAssembly}\" />",
                    "<PackageReference Include=\"Goodb.Abstractions\" Version=\"[$(GoodbVersion)]\" />",
                    StringComparison.Ordinal
                )
        );
    }

    private static Task BuildAsync(
        UserSolution solution,
        string project,
        params string[] options
    ) => ProcessRun.RequireAsync("dotnet", solution.PathOf(project), ["build", .. options]);
}
