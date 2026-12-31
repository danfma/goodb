using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Goodb.SourceGeneration.Emit;
using Goodb.Tool.CommandLine;

namespace Goodb.Tool.Projects;

/// <summary>The framework a project is built for, as MSBuild names it, or those to choose from.</summary>
/// <param name="Name">The one it is built for; empty while the project only lists them.</param>
/// <param name="Listed">Those that it lists, which count only while none is chosen.</param>
/// <param name="Identifier">The family of the framework.</param>
/// <param name="Version">Its version, without the leading <c>v</c>.</param>
internal sealed record TargetFramework(
    string Name,
    IReadOnlyList<string> Listed,
    string Identifier,
    string Version
)
{
    /// <summary>Whether a build of the project gives one assembly.</summary>
    public bool IsChosen => Name.Length > 0 || Listed.Count == 0;
}

/// <summary>Asks MSBuild about a project, with the configuration and framework of a request.</summary>
internal sealed class ProjectEvaluation(ProjectFile project, ProjectRequest request)
{
    public async Task<TargetFramework> TargetFrameworkAsync(CancellationToken cancellationToken)
    {
        using var answer = await QueryAsync(
            [
                "-getProperty:TargetFramework,TargetFrameworks,TargetFrameworkIdentifier,TargetFrameworkVersion",
            ],
            cancellationToken
        );

        return new TargetFramework(
            Property(answer, "TargetFramework"),
            Property(answer, "TargetFrameworks")
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            Property(answer, "TargetFrameworkIdentifier"),
            Property(answer, "TargetFrameworkVersion").TrimStart('v')
        );
    }

    /// <summary>The databases that the project says its schema runs on (077), which needs no build.</summary>
    public async Task<SaidDatabases> DatabaseAsync(CancellationToken cancellationToken)
    {
        // With one property alone MSBuild answers its value as it is, and not as JSON.
        using var answer = await QueryAsync(
            [$"-getProperty:{TargetDatabases.PropertyName},{TargetDatabases.FormerPropertyName}"],
            cancellationToken
        );

        return DatabasesIn(answer);
    }

    /// <summary>Where the assembly of the project and those it runs with are, whether they are there or not.</summary>
    public async Task<BuiltProject> LocateAsync(CancellationToken cancellationToken)
    {
        // Resolves the references without building them, and takes those of packages from where they are.
        using var answer = await QueryAsync(
            [
                "-target:ResolveAssemblyReferences",
                "-property:BuildProjectReferences=false",
                "-property:CopyLocalLockFileAssemblies=true",
                $"-getProperty:TargetPath,{TargetDatabases.PropertyName},{TargetDatabases.FormerPropertyName}",
                "-getItem:ReferenceCopyLocalPaths",
            ],
            cancellationToken
        );

        var dependencies = answer
            .RootElement.GetProperty("Items")
            .GetProperty("ReferenceCopyLocalPaths")
            .EnumerateArray()
            .Where(IsAssembly)
            .Select(x => Metadata(x, "FullPath"))
            .ToList();

        return new BuiltProject(
            project,
            Property(answer, "TargetPath"),
            dependencies,
            DatabasesIn(answer).Database
        );
    }

    private static SaidDatabases DatabasesIn(JsonDocument answer) =>
        TargetDatabases.Parse(
            Property(answer, TargetDatabases.PropertyName),
            Property(answer, TargetDatabases.FormerPropertyName)
        );

    private async Task<JsonDocument> QueryAsync(
        IReadOnlyList<string> queries,
        CancellationToken cancellationToken
    )
    {
        var arguments = new List<string> { "msbuild", project, "-nologo", "-nodeReuse:false" };
        arguments.AddRange(queries);

        if (request.Configuration is not null)
        {
            arguments.Add($"-property:Configuration={request.Configuration}");
        }

        if (request.Framework is not null)
        {
            arguments.Add($"-property:TargetFramework={request.Framework}");
        }

        var run = await DotnetCli.RunAsync(project, arguments, cancellationToken);

        if (run.ExitCode != 0)
        {
            var hint = request.NoBuild ? " With --no-build it has to be restored and built." : "";

            throw new CommandFailedException(
                $"{run.Transcript}\nMSBuild could not read '{project.Name}'.{hint}",
                run.ExitCode
            );
        }

        // Warnings may come before the answer, which starts on a line of its own.
        var answer = run.Output.Split('\n').SkipWhile(x => x.TrimEnd() != "{");

        try
        {
            return JsonDocument.Parse(string.Join('\n', answer));
        }
        catch (JsonException)
        {
            throw new CommandFailedException(
                $"{run.Transcript}\nMSBuild did not answer about '{project.Name}' as expected."
            );
        }
    }

    private static string Property(JsonDocument answer, string name) =>
        answer.RootElement.GetProperty("Properties").GetProperty(name).GetString() ?? "";

    // Native libraries are listed too, and so are the copies for one platform, which the dependency resolver chooses
    // among when the project runs on it.
    private static bool IsAssembly(JsonElement item) =>
        Metadata(item, "Extension").Equals(".dll", StringComparison.OrdinalIgnoreCase)
        && Metadata(item, "Culture").Length == 0
        && Metadata(item, "AssetType") != "native"
        && Metadata(item, "RuntimeIdentifier").Length == 0;

    private static string Metadata(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) ? value.GetString() ?? "" : "";
}
