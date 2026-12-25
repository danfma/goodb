using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Goodb.Abstractions.Migrations;
using Goodb.Tool.CommandLine;
using Goodb.Tool.Projects;

namespace Goodb.Tool.CompiledSchema;

/// <summary>
/// Reads the schema of a built project, as its own process would see it: by running the module initializers of its
/// assemblies, which register their snapshots. The entry point is never run.
/// </summary>
internal static class ProjectSchema
{
    // What the generator names the type that registers the snapshot of an assembly.
    private const string SnapshotType = "Goodb.Generated.__GoodbSchemaSnapshot";

    public static SchemaSnapshot Read(BuiltProject built)
    {
        var context = new ProjectLoadContext(built.AssemblyPath, built.Dependencies);

        try
        {
            var project = context.LoadFromAssemblyPath(built.AssemblyPath);

            var holders = built
                .Dependencies.Where(x =>
                    Path.GetFileNameWithoutExtension(x) != ProjectLoadContext.Shared.Name
                )
                .Select(context.LoadFromAssemblyPath)
                .Where(HoldsSchema)
                .ToList();

            foreach (var assembly in holders.Prepend(project))
            {
                RequireSameAbstractions(assembly);
                RuntimeHelpers.RunModuleConstructor(assembly.ManifestModule.ModuleHandle);
            }

            return SchemaSnapshotRegistry.Current
                ?? throw new CommandFailedException(
                    $"'{built.Project.Name}' has no Goodb schema: neither it nor a project or package it refers to declares "
                        + "an entity in a .goql file that the Goodb generator reads."
                );
        }
        catch (Exception exception) when (exception is not CommandFailedException)
        {
            // What a module initializer throws comes wrapped.
            throw new CommandFailedException(
                $"The schema of '{built.Project.Name}' could not be loaded: {exception.GetBaseException().Message}"
            );
        }
    }

    // Of a project or of a package. Looking for the type in an assembly that does not refer to Goodb could fail on
    // what it does refer to.
    private static bool HoldsSchema(Assembly assembly) =>
        assembly.GetReferencedAssemblies().Any(x => x.Name == ProjectLoadContext.Shared.Name)
        && assembly.GetType(SnapshotType) is not null;

    private static void RequireSameAbstractions(Assembly assembly)
    {
        var other = assembly
            .GetReferencedAssemblies()
            .FirstOrDefault(x =>
                x.Name == ProjectLoadContext.Shared.Name
                && x.Version != ProjectLoadContext.Shared.Version
            );

        if (other is not null)
        {
            throw new CommandFailedException(
                $"'{assembly.GetName().Name}' was built against Goodb.Abstractions {other.Version}, and this tool has "
                    + $"{ProjectLoadContext.Shared.Version}. Use a tool and packages of the same version."
            );
        }
    }
}
