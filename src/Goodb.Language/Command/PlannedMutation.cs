using System.Collections.Generic;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>One statement of a mutation.</summary>
/// <param name="Command">The command it runs.</param>
/// <param name="Root">The entity it writes.</param>
/// <param name="Result">
/// The shape of what it returns: the one written, else what is inferred; null for a count of the rows affected.
/// </param>
/// <param name="Statement">The statement.</param>
/// <param name="Binds">The values it binds, in the order of its parameter numbers.</param>
/// <param name="PositionMembers">The members of the entity that a list keeps the position of its elements in (034).</param>
internal sealed record PlannedCommand(
    CommandModel Command,
    CatalogEntity Root,
    ReturningShape? Result,
    SqlStatement Statement,
    IReadOnlyList<SqlBind> Binds,
    IReadOnlyList<ListPosition> PositionMembers
);

/// <summary>The result of an earlier statement, under its name.</summary>
internal sealed record PlannedBinding(string Name, PlannedCommand Step);

/// <summary>A mutation that passed its rules: its <c>with</c> bindings in the order they run, then its command.</summary>
internal sealed record PlannedMutation(
    IReadOnlyList<PlannedBinding> Bindings,
    PlannedCommand Terminal
);
