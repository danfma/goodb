using System.Collections.Generic;
using Goodb.Migrations.Authoring.Writing;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>A migration as <c>create</c> writes it.</summary>
/// <param name="Statements">What it says, from its first statement.</param>
/// <param name="Unwritten">The entities whose change is left for a later <c>create</c>, as the text says.</param>
/// <param name="UnmovedModules">The modules whose database schema is not changed yet.</param>
internal sealed record MigrationPlan(
    WrittenStatements Statements,
    IReadOnlySet<QualifiedEntityName> Unwritten,
    IReadOnlySet<string> UnmovedModules
)
{
    /// <summary>Its text; empty when there is nothing to write.</summary>
    public string Text => Statements.Text;

    /// <summary>What keeps the migration from being written: with any, there is no file.</summary>
    public IReadOnlyList<DiagnosticInfo> Refused { get; init; } = [];

    /// <summary>Whether it has a <c>declare</c>, whose SQL a person writes.</summary>
    public bool HasDeclare { get; init; }

    /// <summary>Whether it declares an entity whole, which may give a key another type and runs nothing.</summary>
    public bool DeclaresExternals { get; init; }

    /// <summary>
    /// Whether what reads an <c>external view</c> over a table was written as reading that table, which only a replay can
    /// say to hold.
    /// </summary>
    public bool LeftReadersToATable { get; init; }

    /// <summary>Whether a new key of an external entity waits for the next migration (#287).</summary>
    public bool HasKeysThatWait { get; init; }

    /// <summary>Those that <see cref="MovedFunctionClosing"/> still has to close.</summary>
    public IReadOnlyList<MovedFunction> MovedFunctions { get; init; } = [];
}
