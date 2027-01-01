namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>What can have annotations.</summary>
internal enum DeclarationKind
{
    Module,
    Scalar,
    Entity,
    AbstractEntity,
    Trait,

    /// <summary>A <c>view</c> (099).</summary>
    View,
    Alias,
    Member,
    Reference,
    Collection,

    /// <summary>A collection of values, which is a column (037).</summary>
    ValueCollection,

    /// <summary>An extension of the database (043).</summary>
    Extension,

    /// <summary>A <c>session</c> value (041).</summary>
    SessionValue,

    /// <summary>A parameter or the result of a function of the database (062).</summary>
    FunctionValue,

    /// <summary>A function of the database (111).</summary>
    Function,

    /// <summary>A function of the database without a type, which gives nothing (110).</summary>
    FunctionWithoutResult,

    /// <summary>A function that is written in GoodbQL (103).</summary>
    WrittenFunction,

    /// <summary>A member that an <c>extension</c> computes (106).</summary>
    ComputedMember,
}

/// <summary>The declaration that annotations are of.</summary>
/// <param name="Kind">What it is.</param>
/// <param name="Name">Its name.</param>
/// <param name="Entity">For a member, the entity that holds it.</param>
internal sealed record AnnotationTarget(DeclarationKind Kind, string Name, string? Entity = null)
{
    /// <summary>
    /// Whether a migration restates it (031): there the constraints of a scalar and of its member are written out side by
    /// side, so that a constraint may be said twice.
    /// </summary>
    public bool RepeatsConstraints { get; init; }

    /// <summary>The value type of a member or a scalar that has one.</summary>
    public string? ValueType { get; init; }

    /// <summary>The written target type of a reference member, used to distinguish entity references from unresolved types.</summary>
    public string? ReferenceType { get; init; }

    /// <summary>Whether the member is optional (<c>?</c>).</summary>
    public bool IsNullable { get; init; }

    /// <summary>Whether these are rules inside a <c>rules</c> block or <c>alter entity</c> (085), rather than annotations before <c>entity</c>.</summary>
    public bool IsRuleBlock { get; init; }

    /// <summary>Whether the rules are those of a materialized view (099), which has no <c>check</c> and no policy.</summary>
    public bool IsOfAView { get; init; }

    /// <summary>Whether this target stands inside a <c>record</c> (048), which has no <c>rules</c> block or key/default/index annotations.</summary>
    public bool IsInRecord { get; init; }

    /// <summary>Whether something else makes it (049, 099).</summary>
    public bool IsExternal { get; init; }

    public bool IsEntity =>
        Kind is DeclarationKind.Entity or DeclarationKind.AbstractEntity or DeclarationKind.Trait;
}
