namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>What annotations can stand before.</summary>
internal enum DeclarationKind
{
    Module,
    Scalar,
    Entity,
    AbstractEntity,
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
    public bool IsEntity => Kind is DeclarationKind.Entity or DeclarationKind.AbstractEntity;
}

/// <summary>What the annotations of one declaration say.</summary>
/// <param name="Constraints">In the order written.</param>
/// <param name="Column">The column that <c>@column</c> names.</param>
/// <param name="Table">The table that <c>@table</c> names.</param>
/// <param name="Schema">The database schema that <c>@table</c> or <c>@schema</c> names.</param>
internal sealed record DeclaredAnnotations(
    IReadOnlyList<ConstraintModel> Constraints,
    string? Column = null,
    string? Table = null,
    string? Schema = null
);
