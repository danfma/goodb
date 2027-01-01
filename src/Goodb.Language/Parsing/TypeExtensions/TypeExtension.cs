using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing.Functions;

namespace Goodb.SourceGeneration.Parsing.TypeExtensions;

/// <summary>A type whose values, or whose rows, have members that an <c>extension</c> computes (106).</summary>
/// <param name="Name">
/// The type, without the module that may be written in front of it; one that has rows, as it is written.
/// </param>
/// <param name="Base">The value type of its values: the type itself, or that of the scalar.</param>
/// <param name="IsScalar">Whether it is a scalar, whose values alone have the members.</param>
/// <param name="Location">Where the extension names it.</param>
internal sealed record ExtendedType(string Name, string Base, bool IsScalar, LocationInfo Location)
{
    /// <summary>The scalar, or null for a value type.</summary>
    public string? Scalar => IsScalar ? Name : null;

    /// <summary>Whether it is an entity, a trait or a view, so that <c>this</c> is a row and no value.</summary>
    public bool HasRows { get; init; }
}

/// <summary>What <c>extension Type { … }</c> declares (106). One that cannot be used has no members.</summary>
/// <param name="Type">The type that it extends.</param>
/// <param name="Members">Its members, each a function of the value.</param>
internal sealed record TypeExtension(ExtendedType Type, EquatableArray<WrittenFunction> Members);
