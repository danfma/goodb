using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Goodb.Tool.CommandLine;

namespace Goodb.Tool.Projects;

/// <summary>What the build of a project left, as MSBuild tells it.</summary>
/// <param name="Project">The project.</param>
/// <param name="AssemblyPath">Its assembly.</param>
/// <param name="ProjectReferences">The assemblies of the projects it refers to, directly or not.</param>
/// <param name="Dependencies">Every assembly it runs with, outside the framework.</param>
internal sealed record BuiltProject(
    ProjectFile Project,
    string AssemblyPath,
    IReadOnlyList<string> ProjectReferences,
    IReadOnlyList<string> Dependencies
)
{
    private const string NetCore = ".NETCoreApp";

    /// <summary>Builds the project, unless told not to, and asks MSBuild where the assemblies are.</summary>
    public static async Task<BuiltProject> OfAsync(ProjectRequest request)
    {
        var project = ProjectFile.From(request.Project);
        await RequireLoadableFrameworkAsync(project, request);

        if (!request.NoBuild)
        {
            await BuildAsync(project, request);
        }

        return await LocateAsync(project, request);
    }

    // Asked before the build: the SDK may not even build what the tool cannot load.
    private static async Task RequireLoadableFrameworkAsync(
        ProjectFile project,
        ProjectRequest request
    )
    {
        using var answer = await QueryAsync(
            project,
            request,
            "-getProperty:TargetFrameworks,TargetFrameworkIdentifier,TargetFrameworkVersion"
        );
        var frameworks = Property(answer, "TargetFrameworks");

        if (request.Framework is null && frameworks.Length > 0)
        {
            throw new CommandFailedException(
                $"'{project.Name}' targets several frameworks ({frameworks}). Choose one with --framework."
            );
        }

        var identifier = Property(answer, "TargetFrameworkIdentifier");
        var version = Property(answer, "TargetFrameworkVersion").TrimStart('v');
        var newest = new Version(Environment.Version.Major, Environment.Version.Minor);

        if (identifier != NetCore || !Version.TryParse(version, out var target) || target > newest)
        {
            throw new CommandFailedException(
                $"'{project.Name}' targets {identifier} {version}, which the tool cannot load: it runs on .NET "
                    + $"{newest} and loads projects that target .NET up to that version."
            );
        }
    }

    private static async Task BuildAsync(ProjectFile project, ProjectRequest request)
    {
        List<string> arguments = ["build", project, "--nologo", "-v:quiet", "-nodeReuse:false"];

        if (request.Configuration is not null)
        {
            arguments.AddRange(["--configuration", request.Configuration]);
        }

        if (request.Framework is not null)
        {
            arguments.AddRange(["--framework", request.Framework]);
        }

        await Console.Out.WriteLineAsync($"Building {project.Name}...");
        var build = await DotnetCli.RunAsync(project, arguments);

        if (build.ExitCode != 0)
        {
            throw new CommandFailedException(
                $"{build.Transcript}\nThe build of '{project.Name}' failed.",
                build.ExitCode
            );
        }
    }

    private static async Task<BuiltProject> LocateAsync(ProjectFile project, ProjectRequest request)
    {
        // Resolves the references without building them, and takes those of packages from where they are.
        using var answer = await QueryAsync(
            project,
            request,
            "-target:ResolveAssemblyReferences",
            "-property:BuildProjectReferences=false",
            "-property:CopyLocalLockFileAssemblies=true",
            "-getProperty:TargetPath",
            "-getItem:ReferenceCopyLocalPaths"
        );
        var assembly = Property(answer, "TargetPath");

        if (!File.Exists(assembly))
        {
            throw new CommandFailedException(
                $"'{assembly}' is not there: '{project.Name}' has not been built. "
                    + "Run without --no-build, or build it with the same --configuration and --framework."
            );
        }

        var references = answer
            .RootElement.GetProperty("Items")
            .GetProperty("ReferenceCopyLocalPaths")
            .EnumerateArray()
            .Where(x => Metadata(x, "Extension") == ".dll" && Metadata(x, "Culture").Length == 0)
            .Select(x =>
                (Path: Metadata(x, "FullPath"), Source: Metadata(x, "ReferenceSourceTarget"))
            )
            .ToList();

        return new BuiltProject(
            project,
            assembly,
            [.. references.Where(x => x.Source == "ProjectReference").Select(x => x.Path)],
            [.. references.Select(x => x.Path)]
        );
    }

    private static async Task<JsonDocument> QueryAsync(
        ProjectFile project,
        ProjectRequest request,
        params string[] queries
    )
    {
        List<string> arguments = ["msbuild", project, "-nologo", "-nodeReuse:false", .. queries];

        if (request.Configuration is not null)
        {
            arguments.Add($"-property:Configuration={request.Configuration}");
        }

        if (request.Framework is not null)
        {
            arguments.Add($"-property:TargetFramework={request.Framework}");
        }

        var run = await DotnetCli.RunAsync(project, arguments);

        if (run.ExitCode != 0)
        {
            var hint = request.NoBuild ? " With --no-build it has to be restored and built." : "";

            throw new CommandFailedException(
                $"{run.Transcript}\nMSBuild could not read '{project.Name}'.{hint}",
                run.ExitCode
            );
        }

        // Warnings may come before the answer, which starts on a line of its own.
        var lines = run.Output.Split('\n');
        var answer = lines.SkipWhile(x => x.TrimEnd() != "{");

        return JsonDocument.Parse(string.Join('\n', answer));
    }

    private static string Property(JsonDocument answer, string name) =>
        answer.RootElement.GetProperty("Properties").GetProperty(name).GetString() ?? "";

    private static string Metadata(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) ? value.GetString() ?? "" : "";
}
