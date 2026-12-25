using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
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
            AbstractionsCompatibility.RequireSameRelease(built);

            var project = context.LoadFromAssemblyPath(built.AssemblyPath);

            var holders = built
                .Dependencies.Where(x =>
                    Path.GetFileNameWithoutExtension(x) != ProjectLoadContext.Shared.Name
                    && RefersToGoodb(x)
                )
                .Select(x => context.LoadFromAssemblyName(AssemblyName.GetAssemblyName(x)))
                .Where(HoldsSchema)
                .ToList();

            foreach (var assembly in holders.Prepend(project))
            {
                AbstractionsCompatibility.RequireSameNumbers(assembly);
                RuntimeHelpers.RunModuleConstructor(assembly.ManifestModule.ModuleHandle);
            }

            // A project with schema files and no table registers a snapshot too (031). The JSON artifacts would read one
            // as "drop everything", so it is no schema to them.
            return SchemaSnapshotRegistry.Current is { Tables.Count: > 0 } schema
                ? schema
                : throw new CommandFailedException(
                    $"'{built.Project.Name}' has no Goodb schema: neither it nor a project or package it refers to "
                        + "declares an entity in a .goql file that the Goodb generator reads."
                );
        }
        catch (Exception exception) when (exception is not CommandFailedException)
        {
            // What a module initializer throws comes wrapped.
            var cause = exception.GetBaseException();

            throw new CommandFailedException(
                $"The schema of '{built.Project.Name}' could not be loaded: {cause.GetType().Name}: {cause.Message}"
            );
        }
    }

    // Of a project or of a package.
    private static bool HoldsSchema(Assembly assembly) =>
        assembly.GetType(SnapshotType) is not null;

    // Read from the file, without loading it: only an assembly that refers to Goodb can hold a schema, and looking for
    // a type in another one could fail on what it does refer to.
    private static bool RefersToGoodb(string path)
    {
        using var file = File.OpenRead(path);
        using var portableExecutable = new PEReader(file);

        if (!portableExecutable.HasMetadata)
        {
            return false;
        }

        var metadata = portableExecutable.GetMetadataReader();

        return metadata
            .AssemblyReferences.Select(x => metadata.GetAssemblyReference(x).Name)
            .Any(x => metadata.GetString(x) == ProjectLoadContext.Shared.Name);
    }
}
