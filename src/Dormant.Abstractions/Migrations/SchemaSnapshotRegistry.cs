using System.Collections.Generic;

namespace Dormant.Abstractions.Migrations;

/// <summary>
/// Reflection-free registry of the current model's <see cref="SchemaSnapshot"/> (Feature 014), mirroring
/// <c>EntityBindings</c>: the generator emits the snapshot and registers it from a
/// <c>[ModuleInitializer]</c> so the migration tool reads the consumer's current schema with zero
/// reflection. A process hosts one model, so the registry holds a single current snapshot.
/// </summary>
public static class SchemaSnapshotRegistry
{
    private static SchemaSnapshot? _current;

    /// <summary>Registers the current model's snapshot (called from generated code at module init).</summary>
    /// <param name="snapshot">The generated snapshot of the current schema.</param>
    public static void Register(SchemaSnapshot snapshot) => _current = snapshot;

    /// <summary>The current model's snapshot, or <see langword="null"/> if no generated schema is loaded.</summary>
    public static SchemaSnapshot? Current => _current;

    /// <summary>An empty snapshot (the "before" for the very first migration / a fresh database).</summary>
    public static SchemaSnapshot Empty { get; } =
        new(SchemaVersion: 1, Schemas: new List<string>(), Tables: new List<TableSnapshot>());
}
