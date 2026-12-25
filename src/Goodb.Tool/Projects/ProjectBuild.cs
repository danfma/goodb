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
    public static async Task<BuiltProject> OfAsync(ProjectRequest asked)
    {
        var project = ProjectFile.From(asked.Project);
        var request = await WithFrameworkAsync(project, asked);
        var evaluation = new ProjectEvaluation(project, request);
        await RequireLoadableFrameworkAsync(evaluation, project);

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

    // A project that lists its frameworks has no assembly until one of them is chosen, even when it lists only one.
    private static async Task<ProjectRequest> WithFrameworkAsync(
        ProjectFile project,
        ProjectRequest asked
    )
    {
        if (asked.Framework is not null)
        {
            return asked;
        }

        var target = await new ProjectEvaluation(project, asked).TargetFrameworkAsync();

        return target.Listed switch
        {
            [] => asked,
            [var only] => asked with { Framework = only },
            _ => throw new CommandFailedException(
                $"'{project.Name}' targets several frameworks ({string.Join(';', target.Listed)}). "
                    + "Choose one with --framework."
            ),
        };
    }

    // Asked before the build: the SDK may not even build what the tool cannot load.
    private static async Task RequireLoadableFrameworkAsync(
        ProjectEvaluation evaluation,
        ProjectFile project
    )
    {
        var target = await evaluation.TargetFrameworkAsync();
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
