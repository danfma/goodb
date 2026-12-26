using System;
using System.Collections.Generic;
using System.Linq;

namespace Goodb.Abstractions.Migrations;

/// <summary>
/// Reflection-free registry of the current model's <see cref="SchemaSnapshot"/> (Feature 014), mirroring
/// <c>EntityBindings</c>: the generator emits the snapshot of an assembly and registers it from a
/// <c>[ModuleInitializer]</c> so the migration tool reads the consumer's current schema with zero
/// reflection. A process hosts one model: the snapshots of all its assemblies add up.
/// </summary>
public static class SchemaSnapshotRegistry
{
    private static readonly object Gate = new();
    private static readonly List<SchemaSnapshot> Registered = [];

    /// <summary>
    /// The snapshot of every registered schema, or <see langword="null"/> if no generated schema is loaded. Its order
    /// does not depend on the order the assemblies loaded in. It holds the assemblies whose module initializer has run,
    /// which a library that nothing has used yet has not.
    /// </summary>
    /// <exception cref="InvalidOperationException">Two registrations declare the same table.</exception>
    public static SchemaSnapshot? Current
    {
        get
        {
            lock (Gate)
            {
                return Registered.Count == 0 ? null : Combine(Registered);
            }
        }
    }

    /// <summary>
    /// The extensions that the registered schemas declare (043), each once, without what <see cref="Current"/> asks of
    /// their tables.
    /// </summary>
    /// <exception cref="InvalidOperationException">Two registrations give one extension two schemas.</exception>
    public static IReadOnlyList<ExtensionSnapshot> Extensions
    {
        get
        {
            lock (Gate)
            {
                return ExtensionsOf(Registered);
            }
        }
    }

    /// <summary>An empty snapshot (the "before" for the very first migration / a fresh database).</summary>
    public static SchemaSnapshot Empty { get; } =
        new(SchemaVersion: 1, Schemas: new List<string>(), Tables: new List<TableSnapshot>());

    /// <summary>Registers the snapshot of one assembly (called from generated code at module init).</summary>
    /// <param name="snapshot">The generated snapshot of its schema.</param>
    public static void Register(SchemaSnapshot snapshot)
    {
        lock (Gate)
        {
            Registered.Add(snapshot);
        }
    }

    // In the order the generator gives the tables of one assembly, so that splitting a schema over several does not
    // change a migration.
    internal static SchemaSnapshot Combine(IReadOnlyList<SchemaSnapshot> snapshots)
    {
        if (snapshots.Count == 1)
        {
            return snapshots[0];
        }

        var tables = snapshots
            .SelectMany(x => x.Tables)
            .OrderBy(x => x.Schema ?? "", StringComparer.Ordinal)
            .ThenBy(x => x.Name, StringComparer.Ordinal)
            .ToList();

        var twice = tables
            .GroupBy(x => (x.Schema, x.Name))
            .Where(x => x.Count() > 1)
            .Select(x => x.Key.Schema is null ? x.Key.Name : $"{x.Key.Schema}.{x.Key.Name}")
            .ToList();

        if (twice.Count > 0)
        {
            throw new InvalidOperationException(
                "More than one assembly declares the table " + string.Join(", ", twice) + "."
            );
        }

        var schemas = snapshots
            .SelectMany(x => x.Schemas)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();

        var sources = snapshots
            .SelectMany(x => x.Sources)
            .OrderBy(x => x.Path, StringComparer.Ordinal)
            .ThenBy(x => x.NamingConvention, StringComparer.Ordinal)
            .ThenBy(x => x.Text, StringComparer.Ordinal)
            .ToList();

        return new SchemaSnapshot(snapshots.Max(x => x.SchemaVersion), schemas, tables)
        {
            Sources = sources,
            Extensions = ExtensionsOf(snapshots),
        };
    }

    // In the order of the registrations, which within one assembly is that of its declarations.
    private static List<ExtensionSnapshot> ExtensionsOf(IReadOnlyList<SchemaSnapshot> snapshots)
    {
        var extensions = snapshots.SelectMany(x => x.Extensions).Distinct().ToList();

        var twice = extensions
            .GroupBy(x => x.Name, StringComparer.Ordinal)
            .Where(x => x.Count() > 1)
            .Select(x => x.Key)
            .ToList();

        return twice.Count == 0
            ? extensions
            : throw new InvalidOperationException(
                "Assemblies give two schemas to the extension " + string.Join(", ", twice) + "."
            );
    }
}
