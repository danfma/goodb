namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>What annotations can stand before.</summary>
internal enum DeclarationKind
{
    Module,
    Scalar,
    Entity,
    AbstractEntity,
    Trait,
    Alias,
    Member,
    Reference,
    Collection,
}

/// <summary>The declaration that annotations stand before.</summary>
/// <param name="Kind">What it is.</param>
/// <param name="Name">Its name.</param>
/// <param name="Entity">For a member, the entity that holds it.</param>
internal sealed record AnnotationTarget(DeclarationKind Kind, string Name, string? Entity = null)
{
    /// <summary>For a <see cref="DeclarationKind.Collection"/>, which one it is.</summary>
    public ReferenceKind? Collection { get; init; }

    /// <summary>
    /// Whether a migration restates it (031): there the constraints of a scalar and of its member are written out side by
    /// side, so that a constraint may be said twice.
    /// </summary>
    public bool RepeatsConstraints { get; init; }

    public bool IsEntity =>
        Kind is DeclarationKind.Entity or DeclarationKind.AbstractEntity or DeclarationKind.Trait;
}
