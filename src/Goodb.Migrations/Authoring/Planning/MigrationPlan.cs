using System.Collections.Generic;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>A migration as <c>create</c> writes it.</summary>
/// <param name="Text">Its text; empty when there is nothing to write.</param>
/// <param name="Unwritten">The entities whose change is left for a later <c>create</c>, as the text says.</param>
/// <param name="UnmovedModules">The modules whose database schema is not changed yet.</param>
internal sealed record MigrationPlan(
    string Text,
    IReadOnlySet<QualifiedEntityName> Unwritten,
    IReadOnlySet<string> UnmovedModules
)
{
    /// <summary>What keeps the migration from being written: with any, there is no file.</summary>
    public IReadOnlyList<DiagnosticInfo> Refused { get; init; } = [];

    /// <summary>Whether it has a <c>declare</c>, whose SQL a person writes.</summary>
    public bool HasDeclare { get; init; }

    /// <summary>
    /// Whether what reads an <c>external view</c> over a table was written as reading that table, which only a replay can
    /// say to hold.
    /// </summary>
    public bool LeftReadersToATable { get; init; }

    /// <summary>Those that <see cref="MovedFunctionClosing"/> still has to close.</summary>
    public IReadOnlyList<MovedFunction> MovedFunctions { get; init; } = [];
}
