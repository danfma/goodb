using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Goodb.Tool.CommandLine;

namespace Goodb.Tool.Projects;

/// <summary>Builds the project of a request and finds what the build left.</summary>
internal static class ProjectBuild
{
    private const string NetCore = ".NETCoreApp";

    /// <summary>Builds the project, unless told not to, and asks MSBuild where the assemblies are.</summary>
    /// <param name="asked">The project and how to build it.</param>
    /// <param name="progress">
    /// Where it says that it builds: standard error for a command whose output is its result.
    /// </param>
    /// <param name="cancellationToken">Cancellation token, which stops the build.</param>
    public static async Task<BuiltProject> OfAsync(
        ProjectRequest asked,
        TextWriter progress,
        CancellationToken cancellationToken
    )
    {
        var project = ProjectFile.From(asked.Project);
        var request = await ForOneFrameworkAsync(project, asked, cancellationToken);

        if (!request.NoBuild)
        {
            await BuildAsync(project, request, progress, cancellationToken);
        }

        var built = await new ProjectEvaluation(project, request).LocateAsync(cancellationToken);

        return File.Exists(built.AssemblyPath)
            ? built
            : throw new CommandFailedException(
                $"'{built.AssemblyPath}' is not there: '{project.Name}' has not been built. "
                    + "Run without --no-build, or build it with the same --configuration and --framework."
            );
    }

    // The request, with the framework to build for when the project leaves it open: one that lists its frameworks has no
    // assembly until one of them is chosen, even when it lists only one. Asked before the build: the SDK may not even
    // build what the tool cannot load.
    private static async Task<ProjectRequest> ForOneFrameworkAsync(
        ProjectFile project,
        ProjectRequest request,
        CancellationToken cancellationToken
    )
    {
        var target = await new ProjectEvaluation(project, request).TargetFrameworkAsync(
            cancellationToken
        );

        if (target.IsChosen)
        {
            RequireLoadable(project, target);

            return request;
        }

        if (target.Listed is not [var only])
        {
            throw new CommandFailedException(
                $"'{project.Name}' targets several frameworks ({string.Join(';', target.Listed)}). "
                    + "Choose one with --framework."
            );
        }

        var chosen = request with { Framework = only };

        return await ForOneFrameworkAsync(project, chosen, cancellationToken);
    }

    private static void RequireLoadable(ProjectFile project, TargetFramework target)
    {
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

    private static async Task BuildAsync(
        ProjectFile project,
        ProjectRequest request,
        TextWriter progress,
        CancellationToken cancellationToken
    )
    {
        var arguments = new List<string>
        {
            "build",
            project,
            "--nologo",
            "-v:quiet",
            "-nodeReuse:false",
            // The errors of the migration files would stop the commands that resolve them (031).
            "-p:GoodbMigrationChecks=false",
        };

        if (request.Configuration is not null)
        {
            arguments.AddRange(["--configuration", request.Configuration]);
        }

        if (request.Framework is not null)
        {
            arguments.AddRange(["--framework", request.Framework]);
        }

        await progress.WriteLineAsync($"Building {project.Name}...");
        var build = await DotnetCli.RunAsync(project, arguments, cancellationToken);

        if (build.ExitCode != 0)
        {
            throw new CommandFailedException(
                $"{build.Transcript}\nThe build of '{project.Name}' failed.",
                build.ExitCode
            );
        }
    }
}
