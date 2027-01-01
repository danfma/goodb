using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing.TypeExtensions;

namespace Goodb.SourceGeneration.Parsing.Functions;

/// <summary>A value that the body of a function names with <c>let</c>.</summary>
internal sealed record FunctionLet(string Name, Expression Value, LocationInfo Location);

/// <summary>The type that a function says its result has.</summary>
/// <param name="DslType">The value type.</param>
/// <param name="CanBeNull">Whether it was declared with <c>?</c>.</param>
internal sealed record DeclaredResult(string DslType, bool CanBeNull);

/// <summary>That the database keeps what a computed member gives, as <c>@stored</c> says (116).</summary>
/// <param name="Column">The column that <c>@column</c> names, or null for that of the convention.</param>
/// <param name="Location">Where <c>@stored</c> stands.</param>
internal sealed record KeptMember(string? Column, LocationInfo Location);

/// <summary>
/// A function that a module writes in GoodbQL (103). The build writes its body where it is called, so neither the
/// database nor a migration knows of it. A member that an <c>extension</c> computes of a value (106) is one too, with
/// <see cref="This"/> as its only parameter.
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
    /// <summary>
    /// The parameter of a computed member: the value that it is read of. Of a row it is no parameter, and its members are
    /// read by this name as those of a unit are by an alias.
    /// </summary>
    public const string This = "this";

    /// <summary>The type that it is a computed member of (106), or null for a function.</summary>
    public ExtendedType? Extends { get; init; }

    /// <summary>Whether it is a computed member of a row.</summary>
    public bool IsOfRows => Extends is { HasRows: true };

    /// <summary>How the database keeps it, where it is a computed member that is a column too (116); else null.</summary>
    public KeptMember? Kept { get; init; }

    /// <summary>What it is read by after a value or a row, where it is a computed member.</summary>
    public string MemberName => Name.Substring(Name.LastIndexOf('.') + 1);

    /// <summary>What a message calls it at its start.</summary>
    public string Title => TitleOf(Name, Extends);

    /// <summary>Whether the declaration was refused where it was read: its calls then say nothing more.</summary>
    public bool IsBroken { get; init; }

    /// <summary>What a message calls a function, or a member of a type that is extended.</summary>
    public static string TitleOf(string name, ExtendedType? extends) =>
        extends is null ? $"Function '{name}'" : $"Member '{name}'";
}
