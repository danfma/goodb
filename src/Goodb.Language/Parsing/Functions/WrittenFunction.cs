using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Parsing.Functions;

/// <summary>A value that the body of a function names with <c>let</c>.</summary>
internal sealed record FunctionLet(string Name, Expression Value, LocationInfo Location);

/// <summary>The type that a function says its result has.</summary>
/// <param name="DslType">The value type.</param>
/// <param name="CanBeNull">Whether it was declared with <c>?</c>.</param>
internal sealed record DeclaredResult(string DslType, bool CanBeNull);

/// <summary>
/// A function that a module writes in GoodbQL (103). The build writes its body where it is called, so neither the
/// database nor a migration knows of it.
/// </summary>
/// <param name="Name">The name a unit calls it by.</param>
/// <param name="Parameters">Its parameters, in order.</param>
/// <param name="DeclaredResult">The type of its result, or null where it is that of the body.</param>
/// <param name="Lets">The names of the body, in order.</param>
/// <param name="Result">The expression that is its result, or null when the body was refused.</param>
/// <param name="Location">Where it is named.</param>
internal sealed record WrittenFunction(
    string Name,
    EquatableArray<FunctionParameter> Parameters,
    DeclaredResult? DeclaredResult,
    EquatableArray<FunctionLet> Lets,
    Expression? Result,
    LocationInfo Location
)
{
    /// <summary>Whether the declaration was refused where it was read: its calls then say nothing more.</summary>
    public bool IsBroken { get; init; }
}
