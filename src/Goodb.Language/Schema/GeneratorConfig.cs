using Goodb.SourceGeneration.Emit;

namespace Goodb.SourceGeneration;

/// <summary>Equatable build configuration projected from analyzer config options (FR-046/FR-053).</summary>
/// <param name="RootNamespace">The consuming project's root namespace, if known.</param>
/// <param name="ProjectDir">The consuming project's directory, if known.</param>
/// <param name="Naming">The project-level database naming convention (default snake_case).</param>
internal readonly record struct GeneratorConfig(
    string? RootNamespace,
    string? ProjectDir,
    NamingConvention Naming
);
