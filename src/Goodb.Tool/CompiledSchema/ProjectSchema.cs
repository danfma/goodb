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

    /// <summary>The <c>.goql</c> files of the project and of what it refers to.</summary>
    public static IReadOnlyList<SchemaSource> Read(BuiltProject built)
    {
        var context = new ProjectLoadContext(built.AssemblyPath, built.Dependencies);

        try
        {
            AbstractionsCompatibility.RequireSameRelease(built);
            AbstractionsCompatibility.RequireBuiltWithSameRelease(built);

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
                Register(assembly);
            }

            return SchemaSnapshotRegistry.Current is { Sources.Count: > 0 } schema
                ? schema.Sources
                : throw new CommandFailedException(
                    $"'{built.Project.Name}' has no Goodb schema: neither it nor a project or package it refers to "
                        + "has a .goql file that the Goodb generator reads."
                );
        }
        catch (Exception exception) when (exception is not CommandFailedException)
        {
            // What a module initializer throws comes wrapped.
            var cause = exception.GetBaseException();
            var advice = AbstractionsCompatibility.AdviceFor(cause, built);

            throw new CommandFailedException(
                $"The schema of '{built.Project.Name}' could not be loaded: {cause.GetType().Name}: {cause.Message}"
                    + (advice is null ? "" : $"\n{advice}")
            );
        }
    }

    // An assembly that was built before the snapshot carried the files would otherwise leave its entities out, and
    // 'create' would write that they are gone.
    private static void Register(Assembly assembly)
    {
        var before = SchemaSnapshotRegistry.Current;
        RuntimeHelpers.RunModuleConstructor(assembly.ManifestModule.ModuleHandle);
        var after = SchemaSnapshotRegistry.Current;

        var hasTables = (after?.Tables.Count ?? 0) > (before?.Tables.Count ?? 0);
        var hasFiles = (after?.Sources.Count ?? 0) > (before?.Sources.Count ?? 0);

        if (hasTables && !hasFiles)
        {
            throw new CommandFailedException(
                $"'{assembly.GetName().Name}' was built by a Goodb whose assemblies do not carry the text of their "
                    + ".goql files. Build it with the version of the tool."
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
