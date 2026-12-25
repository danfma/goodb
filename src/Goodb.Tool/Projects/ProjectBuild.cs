using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Goodb.Tool.CommandLine;

namespace Goodb.Tool.Projects;

/// <summary>Builds the project of a request and finds what the build left.</summary>
internal static class ProjectBuild
{
    private const string NetCore = ".NETCoreApp";

    /// <summary>Builds the project, unless told not to, and asks MSBuild where the assemblies are.</summary>
    public static async Task<BuiltProject> OfAsync(ProjectRequest request)
    {
        var project = ProjectFile.From(request.Project);
        var evaluation = new ProjectEvaluation(project, request);
        await RequireLoadableFrameworkAsync(evaluation, project, request);

        if (!request.NoBuild)
        {
            await BuildAsync(project, request);
        }

        var built = await evaluation.LocateAsync();

        return File.Exists(built.AssemblyPath)
            ? built
            : throw new CommandFailedException(
                $"'{built.AssemblyPath}' is not there: '{project.Name}' has not been built. "
                    + "Run without --no-build, or build it with the same --configuration and --framework."
            );
    }

    // Asked before the build: the SDK may not even build what the tool cannot load.
    private static async Task RequireLoadableFrameworkAsync(
        ProjectEvaluation evaluation,
        ProjectFile project,
        ProjectRequest request
    )
    {
        var target = await evaluation.TargetFrameworkAsync();

        if (request.Framework is null && target.Several.Length > 0)
        {
            throw new CommandFailedException(
                $"'{project.Name}' targets several frameworks ({target.Several}). Choose one with --framework."
            );
        }

        var newest = new Version(Environment.Version.Major, Environment.Version.Minor);

        if (
            target.Identifier != NetCore
            || !Version.TryParse(target.Version, out var version)
            || version > newest
        )
        {
            throw new CommandFailedException(
                $"'{project.Name}' targets {target.Identifier} {target.Version}, which the tool cannot load: it runs "
                    + $"on .NET {newest} and loads projects that target .NET up to that version."
            );
        }
    }

    private static async Task BuildAsync(ProjectFile project, ProjectRequest request)
    {
        var arguments = new List<string>
        {
            "build",
            project,
            "--nologo",
            "-v:quiet",
            "-nodeReuse:false",
        };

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
}
