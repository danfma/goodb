using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using Goodb.Abstractions.Migrations;

namespace Goodb.Tool.CompiledSchema;

/// <summary>
/// Loads the assemblies of the project of a user beside those of the tool. Goodb.Abstractions is the one of the tool:
/// with another copy, the registry that the code of the user fills would not be the one the tool reads.
/// </summary>
internal sealed class ProjectLoadContext : AssemblyLoadContext
{
    private readonly AssemblyDependencyResolver _resolver;

    private readonly Dictionary<string, string> _dependencies = new(
        StringComparer.OrdinalIgnoreCase
    );

    public ProjectLoadContext(string assemblyPath, IReadOnlyList<string> dependencies)
    {
        _resolver = new AssemblyDependencyResolver(assemblyPath);

        foreach (var dependency in dependencies)
        {
            _dependencies[Path.GetFileNameWithoutExtension(dependency)] = dependency;
        }
    }

    public static AssemblyName Shared { get; } = typeof(SchemaSnapshotRegistry).Assembly.GetName();

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        if (assemblyName.Name == Shared.Name)
        {
            return null;
        }

        // The resolver knows which copy is for this platform. A library has no copy of its packages beside it, though,
        // which MSBuild knows the place of.
        var path =
            _resolver.ResolveAssemblyToPath(assemblyName)
            ?? _dependencies.GetValueOrDefault(assemblyName.Name!);

        return path is null ? null : LoadFromAssemblyPath(path);
    }

    protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
    {
        var path = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);

        return path is null ? IntPtr.Zero : LoadUnmanagedDllFromPath(path);
    }
}
