using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Goodb.Abstractions.Migrations;
using Goodb.Tool.CommandLine;
using Goodb.Tool.Projects;

namespace Goodb.Tool.CompiledSchema;

/// <summary>A project and the tool have to be of one version of Goodb.Abstractions.</summary>
internal static class AbstractionsCompatibility
{
    private static readonly ReleaseVersion Own = ReleaseVersion.Of(
        typeof(SchemaSnapshotRegistry).Assembly
    );

    // The copy the project would run with: two previews of one version have the same numbers in their assemblies.
    public static void RequireSameRelease(BuiltProject built)
    {
        var copy = built.Dependencies.FirstOrDefault(x =>
            Path.GetFileNameWithoutExtension(x) == ProjectLoadContext.Shared.Name
        );

        if (copy is null)
        {
            return;
        }

        var other = ReleaseVersion.OfFile(copy);

        if (other != Own)
        {
            throw OtherVersion(built.Project.Name, other, Own);
        }
    }

    // The packages may have been updated after the build, which --no-build does not see (#228): the project then runs
    // with the copy of this tool and was compiled against another one.
    public static void RequireBuiltWithSameRelease(BuiltProject built)
    {
        if (DependencyManifest.AbstractionsOf(built.AssemblyPath) is { } other && other != Own)
        {
            throw new CommandFailedException(BuiltWithOther(built.AssemblyPath, other));
        }
    }

    /// <summary>
    /// What to do about an assembly that asks for a type or a member that is not there, as one that was built with
    /// another version of Goodb does; null for any other failure.
    /// </summary>
    public static string? AdviceFor(Exception cause, BuiltProject built)
    {
        if (cause is not (TypeLoadException or MissingMemberException))
        {
            return null;
        }

        // A package has no manifest beside it, so not every assembly can be told.
        var others = built
            .Dependencies.Select(x => (Path: x, Version: DependencyManifest.AbstractionsOf(x)))
            .Where(x => x.Version is { } version && version != Own)
            .Select(x => BuiltWithOther(x.Path, x.Version!.Value))
            .ToList();

        return others.Count > 0
            ? string.Join('\n', others)
            : $"'{built.Project.Name}', or a project or package it refers to, may have been built with another version "
                + $"of Goodb. Build it again with packages of the version of this tool, {Own}.";
    }

    // An assembly may have been built against other numbers than the copy it runs with.
    public static void RequireSameNumbers(Assembly assembly)
    {
        var other = assembly
            .GetReferencedAssemblies()
            .FirstOrDefault(x =>
                x.Name == ProjectLoadContext.Shared.Name
                && x.Version != ProjectLoadContext.Shared.Version
            );

        if (other is not null)
        {
            throw OtherVersion(
                assembly.GetName().Name!,
                $"{other.Version}",
                $"{ProjectLoadContext.Shared.Version}"
            );
        }
    }

    private static string BuiltWithOther(string assemblyPath, ReleaseVersion other) =>
        $"'{Path.GetFileNameWithoutExtension(assemblyPath)}' was built with Goodb.Abstractions {other}, and this tool "
        + $"has {Own}. Build it again with packages of the version of the tool.";

    private static CommandFailedException OtherVersion(
        string builtName,
        string other,
        string own
    ) =>
        new(
            $"'{builtName}' was built against Goodb.Abstractions {other}, and this tool has {own}. "
                + "Use a tool and packages of the same version."
        );
}
