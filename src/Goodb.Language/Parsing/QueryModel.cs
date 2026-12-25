using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>Parsed + validated queries for one GoodbQL query file (<c>.goql</c>). Equatable for caching.</summary>
/// <param name="ModuleName">The declared module (shared with the schema; drives the namespace).</param>
/// <param name="FilePath">The query file path (used to derive the generated namespace, FR-046).</param>
/// <param name="Queries">The declared queries, in source order.</param>
/// <param name="Diagnostics">Syntax diagnostics collected while building the model.</param>
internal sealed record QueryFile(
    string ModuleName,
    string FilePath,
    EquatableArray<QueryModel> Queries,
    EquatableArray<DiagnosticInfo> Diagnostics
)
{
    /// <summary>Whether the file is free of error-severity diagnostics and safe to emit.</summary>
    public bool IsValid => Diagnostics.Count == 0;
}

/// <summary>A single declared query (003: <c>from alias in Entity [where …] [order by …] select …</c>).</summary>
/// <param name="Name">The unit's authored snake_case name (becomes a PascalCase method via <see cref="Emit.Naming.ToPascalCase"/>).</param>
/// <param name="RootEntity">The entity being selected (the <c>from</c> subject).</param>
/// <param name="Alias">The subject alias declared in <c>from alias in Entity</c> (003 — member refs are alias-qualified).</param>
/// <param name="Parameters">Declared parameters, in source order.</param>
/// <param name="ProjectionFields">Projected field names; empty ⇒ full-entity result.</param>
/// <param name="Filters">The condition of each <c>where</c>, in source order; all of them apply.</param>
/// <param name="OrderBy">Order-by terms, in source order.</param>
/// <param name="Skip">The <c>skip</c> clause, or null.</param>
/// <param name="Take">The <c>take</c> clause, or null.</param>
/// <param name="Shape">The 009 root-object select shape, or null for full-entity / flat-projection selects.</param>
/// <param name="Composition">The 009 free-composition select, or null.</param>
/// <param name="IntoType">The 009 US3 <c>into</c> target — a user-owned record type name to materialize into, or null.</param>
/// <param name="Group">The 022 group that holds the query, or null.</param>
/// <param name="NameLocation">Where the query is named.</param>
internal sealed record QueryModel(
    string Name,
    string RootEntity,
    string Alias,
    EquatableArray<QueryParameter> Parameters,
    EquatableArray<SelectedMember> ProjectionFields,
    EquatableArray<WhereClause> Filters,
    EquatableArray<OrderTerm> OrderBy,
    PageBound? Skip,
    PageBound? Take,
    SelectShape? Shape = null,
    FreeComposition? Composition = null,
    string? IntoType = null,
    GroupName? Group = null,
    LocationInfo? NameLocation = null
)
{
    /// <summary>Whether the result is a flat projection (vs a full entity).</summary>
    public bool IsProjection => ProjectionFields.Count > 0;

    /// <summary>Whether the result is an EdgeQL-style root-object shape (009 US1).</summary>
    public bool IsShaped => Shape is not null;

    /// <summary>Whether the result is a free composition of named members (009 US2).</summary>
    public bool IsComposed => Composition is not null;

    /// <summary>
    /// Whether the query needs the relational SELECT, with qualified columns and joins: a shape, a composition, or a
    /// filter through a relationship (<c>alias.reference.member</c>).
    /// </summary>
    public bool IsRelational =>
        IsShaped
        || IsComposed
        || Filters.Any(x => x.Condition.Navigates)
        || OrderBy.Any(x => x.Key.Navigates);
}

/// <summary>
/// A free-composition select: <c>select { name = expr, … }</c> — a brand-new result object whose named
/// members are drawn from in-scope sources/navigation (009 US2). This slice supports scalar members
/// (own column or a to-one navigation path); nested-shape members and multi-source <c>with</c> are later.
/// </summary>
/// <param name="Members">The named members, in source order.</param>
internal sealed record FreeComposition(EquatableArray<CompositionMember> Members);

/// <summary>One named member of a <see cref="FreeComposition"/>: <c>name = expression</c>.</summary>
/// <param name="Name">The result member name.</param>
/// <param name="Value">What it holds.</param>
/// <param name="Location">Where the composition names it.</param>
internal sealed record CompositionMember(string Name, Expression Value, LocationInfo Location);

/// <summary>A member of the entity that a projection or a <c>returning</c> lists.</summary>
/// <param name="Name">The member name.</param>
/// <param name="Location">Where the list names it.</param>
internal sealed record SelectedMember(string Name, LocationInfo? Location);

/// <summary>
/// A root-object select shape: <c>select alias { node, ref: { … } }</c> (009 US1). The result type is a
/// generated nested immutable record matching the shape.
/// </summary>
/// <param name="RootAlias">The shaped root alias (the <c>a</c> in <c>select a { … }</c>).</param>
/// <param name="Nodes">The shape members, in source order.</param>
internal sealed record SelectShape(string RootAlias, EquatableArray<ShapeNode> Nodes);

/// <summary>
/// One member of a shape: a scalar field (<see cref="IsRef"/> false), the shape of a reference or of a collection
/// (<see cref="IsRef"/> true, with its own <see cref="Children"/>), or one member of the elements of a collection
/// (<see cref="IsSingleMember"/>).
/// </summary>
/// <param name="Name">The field or reference name (bare, resolved against the node's entity).</param>
/// <param name="IsRef">Whether this is a nested reference shape.</param>
/// <param name="Children">The nested shape members (for a reference node).</param>
/// <param name="Location">Where the shape names it.</param>
internal sealed record ShapeNode(
    string Name,
    bool IsRef,
    EquatableArray<ShapeNode> Children,
    LocationInfo Location
)
{
    /// <summary>
    /// The one member that stands for each element of a collection, as written after <c>:</c>: a name, or the names of a
    /// path. Empty for every other node.
    /// </summary>
    public EquatableArray<string> Member { get; init; }

    /// <summary>Whether <see cref="Member"/> stands for the elements.</summary>
    public bool IsSingleMember => Member.Count > 0;
}

/// <summary>A declared query parameter.</summary>
/// <param name="Name">The parameter name.</param>
/// <param name="DslType">The GoodbQL type as written.</param>
/// <param name="ClrType">The mapped CLR type, or empty when unknown.</param>
/// <param name="IsList">Whether declared <c>List&lt;T&gt;</c>; the types are those of its values.</param>
/// <param name="IsOptional">Whether declared <c>optional</c> (FR-012/FR-031): a filter on it is a conditional fragment.</param>
internal sealed record QueryParameter(
    string Name,
    string DslType,
    string ClrType,
    bool IsOptional = false,
    bool IsList = false
);

/// <summary>An order-by term.</summary>
/// <param name="Key">What the rows are sorted by.</param>
/// <param name="Descending">Whether the term is descending.</param>
internal sealed record OrderTerm(Expression Key, bool Descending);

/// <summary>A <c>skip</c> or <c>take</c>: an integer literal or a parameter.</summary>
/// <param name="Parameter">The parameter, or null for a literal.</param>
/// <param name="Literal">The literal when there is no parameter.</param>
/// <param name="When">The parameters of <c>when</c>; empty when the clause always applies.</param>
/// <param name="Location">Where the clause is.</param>
internal sealed record PageBound(
    ParameterExpression? Parameter,
    int Literal,
    EquatableArray<ParameterExpression> When,
    LocationInfo Location
);
