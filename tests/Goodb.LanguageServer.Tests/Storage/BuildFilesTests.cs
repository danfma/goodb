using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Goodb.LanguageServer.Projects;
using Goodb.LanguageServer.Storage;
using Goodb.LanguageServer.Tests.Client;
using Goodb.LanguageServer.Tests.Workspaces;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.LanguageServer.Tests.Storage;

// Feature 039: the files that the server takes for a project are those that the build gives to the generator. MSBuild
// is asked which those are, with the targets of the package.
public sealed class BuildFilesTests
{
    private static readonly string[] Saved =
    [
        "app.goql",
        ".draft.goql",
        "schema/shop.goql",
        "schema/bin/nested.goql",
        "schema/.cache/hidden.goql",
        "bin/output.goql",
        "obj/intermediate.goql",
        ".git/hidden.goql",
        "node_modules/package/module.goql",
        "jspm_packages/module.goql",
        "bower_components/module.goql",
        "wwwroot/page.goql",
        "migrations/0001_first.goml",
        "migrations/0002_former.goqm",
        "migrations/migrations.lock",
        "migrations/old/0002_nested.goml",
        "schema/migrations/0001_other.goml",
        "elsewhere/0001_other.goml",
    ];

    [Test]
    [Arguments("Microsoft.NET.Sdk")]
    [Arguments("Microsoft.NET.Sdk.Web")]
    [Arguments("Microsoft.NET.Sdk.Worker")]
    [Arguments("Microsoft.NET.Sdk.Razor")]
    public async Task The_files_of_a_project_are_those_of_its_build(string sdk)
    {
        using var project = new SampleProject(hasProjectFile: false);

        project.Save(
            "Shop.csproj",
            $"""
            <Project Sdk="{sdk}">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
              <Import Project="{Targets()}" />
            </Project>
            """
        );

        foreach (var name in Saved)
        {
            project.Save(name, string.Empty);
        }

        using var told = new ToldDiagnostics();
        var store = new FileSystemProjectStore(told);
        var folder = ProjectFolder.From(project.Folder);

        var taken = Relative(store.FilesOf(store.BuildOf(folder)).Files, project.Folder);
        var built = Relative(await FilesOfTheBuild(project), project.Folder);

        await Assert.That(built).Contains("schema/shop.goql");
        await Assert.That(taken).IsEqualTo(built);
    }

    private static string Relative(IEnumerable<string> paths, string folder) =>
        string.Join(
            '\n',
            paths
                .Select(x => Path.GetRelativePath(folder, x).Replace('\\', '/'))
                .Order(StringComparer.Ordinal)
        );

    private static async Task<IEnumerable<string>> FilesOfTheBuild(SampleProject project)
    {
        var start = new ProcessStartInfo(
            "dotnet",
            [
                "msbuild",
                project.PathOf("Shop.csproj"),
                "-target:_GoodbAddFiles",
                "-getItem:AdditionalFiles",
                "-nodeReuse:false",
            ]
        )
        {
            RedirectStandardOutput = true,
            WorkingDirectory = project.Folder,
        };

        using var build = Process.Start(start)!;
        var said = await build.StandardOutput.ReadToEndAsync();
        await build.WaitForExitAsync();

        await Assert.That(build.ExitCode).IsEqualTo(0);

        return JsonNode.Parse(said)!["Items"]!["AdditionalFiles"]!
            .AsArray()
            .Select(x => x!["FullPath"]!.GetValue<string>());
    }

    private static string Targets([CallerFilePath] string thisFile = "") =>
        Path.GetFullPath(
            Path.Combine(
                Path.GetDirectoryName(thisFile)!,
                "../../../src/Goodb.SourceGeneration/build/Goodb.SourceGeneration.targets"
            )
        );
}
