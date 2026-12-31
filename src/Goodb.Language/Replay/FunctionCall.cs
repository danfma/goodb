using System;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Replay;

/// <summary>A call of a function of the database that a table holds: in a default (066) or in an index (101).</summary>
/// <param name="Entity">The entity of the table, live or kept.</param>
/// <param name="Owner">How a message names the entity: with its module where it is of another one.</param>
/// <param name="Member">The member with the default, or the call as an index writes it.</param>
/// <param name="Module">The module of the function.</param>
/// <param name="Function">The name of the function.</param>
/// <param name="Place">What holds the call, as a message says it.</param>
/// <param name="ProblemWith">Why the call does not fit the functions given to it, or null.</param>
internal sealed record FunctionCall(
    ReplayedEntity Entity,
    string Owner,
    string Member,
    string Module,
    string Function,
    string Place,
    Func<DeclaredFunctions, string?> ProblemWith
);
