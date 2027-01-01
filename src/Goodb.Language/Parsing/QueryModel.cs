using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Schema;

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
    /// <remarks>A removed form (105) leaves its unit out and no other, and the unit may have more of them.</remarks>
    public bool IsValid =>
        Diagnostics.All(x => x.Descriptor == DiagnosticDescriptors.RemovedDeclarationSyntax);

    /// <summary>The queries of a file as it was parsed.</summary>
    public static QueryFile Of(string filePath, UnitParseResult parse) =>
        new(
            parse.ModuleName,
            filePath,
            new EquatableArray<QueryModel>([.. parse.Queries]),
            new EquatableArray<DiagnosticInfo>([.. parse.Diagnostics])
        );
}

/// <summary>A single declared query (003: <c>from alias in Entity … select …</c>).</summary>
/// <param name="Name">The unit's authored snake_case name (becomes a PascalCase method via <see cref="Emit.Naming.ToPascalCase"/>).</param>
/// <param name="Parameters">Declared parameters, in source order.</param>
/// <param name="Body">What it reads and returns.</param>
/// <param name="Group">The 022 group that holds the query, or null.</param>
/// <param name="NameLocation">Where the query is named.</param>
internal sealed record QueryModel(
    string Name,
    EquatableArray<QueryParameter> Parameters,
    QueryBlockModel Body,
    GroupName? Group = null,
    LocationInfo? NameLocation = null
)
{
    /// <summary>The name that the one value of a query without <c>from</c> has among its values (042).</summary>
    public const string OneValueName = "value";

    /// <summary>Where the group that holds it is named (022).</summary>
    public LocationInfo? GroupLocation { get; init; }

    /// <summary>
    /// Every parameter of the list, those of a type that is none as well, for the rules that do not read the type.
    /// </summary>
    public IEnumerable<QueryParameter> DeclaredParameters => Parameters.Concat(Unfinished.Untyped);

    /// <summary>
    /// Whether a query without <c>from</c> selects one value rather than named ones (042, 056), or one with it the value of
    /// one member (114).
    /// </summary>
    public bool SelectsOneValue { get; init; }

    /// <summary>Whether the query gives one row or none, as <c>select one</c> says (114), and no list.</summary>
    public bool GivesOneRow => Body.Select.One is not null;

    /// <summary>Whether the query has no <c>from</c> clause, and so answers one row (042, 056).</summary>
    public bool WithoutFrom => Body.Alias.Length == 0;

    /// <summary>Whether the query was declared with <c>stream</c>, returning an async stream instead of a list (081).</summary>
    public bool IsStream { get; init; }

    /// <summary>What the parser could not take of the unit (036).</summary>
    public UnfinishedParts Unfinished { get; init; } = UnfinishedParts.None;

    /// <summary>The entity being selected (the <c>from</c> subject).</summary>
    public string RootEntity => Body.Source;

    /// <summary>The subject alias declared in <c>from alias in Entity</c> (003 — member refs are alias-qualified).</summary>
    public string Alias => Body.Alias;

    /// <summary>Whether it is what a <c>view</c> is read from (099), and no unit.</summary>
    public bool IsOfAView { get; init; }

    /// <summary>The text of the query of a <c>view</c>, which a migration repeats; empty for a unit.</summary>
    public string ViewText { get; init; } = string.Empty;

    public EquatableArray<SelectedMember> ProjectionFields => Body.Select.Projection;

    public SelectShape? Shape => Body.Select.Shape;

    public FreeComposition? Composition => Body.Select.Composition;

    /// <summary>The 009 US3 <c>into</c> target — a user-owned record type name to materialize into, or null.</summary>
    public string? IntoType => Body.Select.Into?.TypeName;

    /// <summary>Whether the result is a flat projection (vs a full entity).</summary>
    public bool IsProjection => ProjectionFields.Count > 0;

    /// <summary>Whether the result is an EdgeQL-style root-object shape (009 US1).</summary>
    public bool IsShaped => Shape is not null;

    /// <summary>Whether the result is a free composition of named members (009 US2).</summary>
    public bool IsComposed => Composition is not null;

    /// <summary>
    /// Whether the query needs columns qualified by an alias: it returns a shape or a composition, reads through a
    /// relationship, introduces a name, or reads a collection.
    /// </summary>
    public bool IsRelational =>
        IsShaped
        || IsComposed
        || Body.Select.Distinct
        || Body.Locks.Count > 0
        || Body.Clauses.Any(x => x is LetClause or JoinClause or GroupClause or PickClause)
        || IsFilteredAfterPage
        || Body.WrittenInLoop.Any(x => x.Navigates || x.ReadsCollection);

    private bool IsFilteredAfterPage =>
        Body
            .Clauses.SkipWhile(x => x is not (SkipClause or TakeClause))
            .Any(x => x is WhereClause or OrderClause);
}

/// <summary>
/// One <c>from … select</c>: the body of a query, or a query in parentheses (026).
/// </summary>
/// <param name="Alias">The name a row of the source has.</param>
/// <param name="Source">An entity, or, in parentheses, a collection of a row as <c>c.orders</c>.</param>
/// <param name="SourceSegments">The source as a path, when it is one.</param>
/// <param name="Clauses">The clauses, in the order they are read.</param>
/// <param name="Select">What is returned.</param>
/// <param name="Location">Where the alias is declared.</param>
internal sealed record QueryBlockModel(
    string Alias,
    string Source,
    EquatableArray<NameSegment> SourceSegments,
    EquatableArray<QueryClause> Clauses,
    SelectModel Select,
    LocationInfo Location
)
{
    /// <summary>The row locks of the query (059, 121). They filter nothing, so they are apart from the clauses.</summary>
    public EquatableArray<LockClause> Locks { get; init; }

    /// <summary>Whether the query wrote a <c>select</c> clause (087: optional inside <c>count</c> and <c>any</c>).</summary>
    public bool HasSelect { get; init; } = true;

    /// <summary>Whether the single-segment source names a <c>let</c> collection inside an aggregate (087).</summary>
    public bool IsLetSource { get; init; }

    /// <summary>Whether the single-segment source names a <c>group … by … into g</c> alias (087).</summary>
    public bool IsGroupSource { get; init; }

    /// <summary>
    /// The <c>let</c>s before the <c>from</c>, which are outside of its loop (107): one value, or the name of a query in
    /// parentheses (098).
    /// </summary>
    public EquatableArray<LetClause> LetsBefore { get; init; } = new([]);

    /// <summary>
    /// The queries whose rows are the source (098), as <c>(…) also (…)</c>; none where the source is an entity or a
    /// collection. A name that a <c>let</c> gave to a query is that query here.
    /// </summary>
    public EquatableArray<SubqueryExpression> SourceQueries { get; init; } = new([]);

    /// <summary>Whether the source is made of queries (098).</summary>
    public bool ReadsQueries => SourceQueries.Count > 0;

    /// <summary>The <c>group … by … into …</c> clause of this query block, or null (087).</summary>
    public GroupClause? Group => Clauses.OfType<GroupClause>().FirstOrDefault();

    /// <summary>All that is written: what is before the <c>from</c>, and <see cref="WrittenInLoop"/>.</summary>
    public IEnumerable<Expression> Written => LetsBefore.Select(x => x.Value).Concat(WrittenInLoop);

    /// <summary>The queries of the source, and the expressions of the clauses and of the result, as they are written.</summary>
    public IEnumerable<Expression> WrittenInLoop =>
        SourceQueries
            .Select(x => (Expression)x)
            .Concat(Clauses.SelectMany(x => x.Expressions))
            .Concat(Select.Expressions);

    /// <summary>Those that are in no clause that a <c>when</c> may leave out (102).</summary>
    public IEnumerable<Expression> WrittenWithoutWhen =>
        LetsBefore
            .Select(x => x.Value)
            .Concat(SourceQueries)
            .Concat(Clauses.SelectMany(x => x.ExpressionsWithoutWhen))
            .Concat(Select.Expressions);

    /// <summary>Those expressions and every part of them.</summary>
    public IEnumerable<Expression> Expressions => Written.SelectMany(x => x.DescendantsAndSelf());
}

/// <summary>A clause between <c>from</c> and <c>select</c>.</summary>
internal abstract record QueryClause
{
    /// <summary>The expressions the clause is made of.</summary>
    public abstract IEnumerable<Expression> Expressions { get; }

    /// <summary>Those that no <c>when</c> of the clause may leave out.</summary>
    public virtual IEnumerable<Expression> ExpressionsWithoutWhen => Expressions;
}

/// <summary><c>let name = value</c>.</summary>
internal sealed record LetClause(string Name, Expression Value, LocationInfo Location) : QueryClause
{
    /// <summary>
    /// Whether the value may be a collection, which is what the text alone can tell: a query in parentheses, or a
    /// path or name, which may also be a value.
    /// </summary>
    public bool NamesCollection => Value.Unwrapped is SubqueryExpression or NameExpression;

    public override IEnumerable<Expression> Expressions => [Value];
}

/// <summary>
/// <c>join alias in Entity on condition</c> or <c>join alias in row.reference</c> (120), or <c>left join</c>.
/// </summary>
/// <param name="Alias">The name of the row that is joined.</param>
/// <param name="Source">The entity alone, or the path that begins at a row.</param>
/// <param name="IsLeft">Whether a row stays where none is joined to it.</param>
/// <param name="On">The condition, which only a path may leave out.</param>
/// <param name="Location">Where the name is.</param>
internal sealed record JoinClause(
    string Alias,
    EquatableArray<NameSegment> Source,
    bool IsLeft,
    JoinCondition? On,
    LocationInfo Location
) : QueryClause
{
    /// <summary>The entity that is named, or null where a path is followed.</summary>
    public NameSegment? Entity => Source.Count == 1 ? Source[0] : null;

    /// <summary>The path to a reference or to a collection, or null where an entity is named.</summary>
    public NameExpression? Path =>
        Source.Count > 1 ? new NameExpression(Source, Source[0].Location) : null;

    /// <summary>
    /// Whether it is of a migration, which a database may have run as it is, so that no other way to write it is asked for.
    /// </summary>
    public bool IsOfAMigration { get; init; }

    public override IEnumerable<Expression> Expressions =>
        new Expression?[] { Path, On?.Condition }.OfType<Expression>();
}

/// <summary>What follows the <c>on</c> of a <c>join</c>.</summary>
/// <param name="Condition">The condition.</param>
/// <param name="Text">Its text.</param>
/// <param name="Parts">The texts that its outermost <c>&amp;&amp;</c> join, without parentheses around them all.</param>
/// <param name="Location">All of it.</param>
internal sealed record JoinCondition(
    Expression Condition,
    string Text,
    EquatableArray<string> Parts,
    LocationInfo Location
);

/// <summary><c>order by</c> with its keys.</summary>
internal sealed record OrderClause(EquatableArray<OrderTerm> Terms) : QueryClause
{
    /// <summary>The parameters of the <c>when</c> that leaves the position out (122); empty where it always applies.</summary>
    public EquatableArray<ParameterExpression> When { get; init; } = new([]);

    /// <summary>The clause as it is written, without its <c>when</c>.</summary>
    public string Text { get; init; } = string.Empty;

    /// <summary>Whether it says what row its page begins after (122).</summary>
    public bool HasPosition => Terms.Any(x => x.After is not null);

    public override IEnumerable<Expression> Expressions =>
        Keys.Concat(Terms.Select(x => x.After).OfType<Expression>());

    public override IEnumerable<Expression> ExpressionsWithoutWhen => Keys;

    /// <summary>What the rows are sorted by, which no <c>when</c> leaves out.</summary>
    private IEnumerable<Expression> Keys => Terms.Select(x => x.Key);
}

/// <summary><c>skip</c>.</summary>
internal sealed record SkipClause(PageBound Bound) : QueryClause
{
    public override IEnumerable<Expression> Expressions => [];
}

/// <summary><c>take</c>.</summary>
internal sealed record TakeClause(PageBound Bound) : QueryClause
{
    public override IEnumerable<Expression> Expressions => [];
}

/// <summary><c>pick n per key, …</c>: of the rows of each key, the first ones in the order before it (094).</summary>
/// <param name="Bound">How many rows of each key are kept. It has no <c>when</c>.</param>
/// <param name="Keys">What the rows are told apart by.</param>
internal sealed record PickClause(PageBound Bound, EquatableArray<Expression> Keys) : QueryClause
{
    public override IEnumerable<Expression> Expressions => Keys;
}

/// <summary><c>group &lt;rows&gt; by &lt;key&gt;, … into &lt;name&gt;</c> (087).</summary>
internal sealed record GroupClause(
    GroupedRows Rows,
    EquatableArray<GroupKey> Keys,
    string Alias,
    LocationInfo AliasLocation,
    LocationInfo Location
) : QueryClause
{
    public override IEnumerable<Expression> Expressions =>
        Rows.Expressions.Concat(Keys.Select(x => x.Value));
}

/// <summary>What each group holds: one row alias (<c>group o</c>) or named members (<c>group { o.total; c.rate; net }</c>).</summary>
internal sealed record GroupedRows(
    string? Alias,
    LocationInfo? AliasLocation,
    EquatableArray<CompositionMember> Members,
    LocationInfo Location
)
{
    public bool IsShape => Alias is null;

    public IEnumerable<Expression> Expressions => Members.Select(x => x.Value);
}

/// <summary>One grouping key: <c>name = value</c>, or a path taking the name of its last segment (087).</summary>
internal sealed record GroupKey(
    string Name,
    Expression Value,
    LocationInfo NameLocation,
    LocationInfo Location
);

/// <summary>What a <c>select</c> returns. With none of the forms, the row itself.</summary>
internal sealed record SelectModel(
    EquatableArray<SelectedMember> Projection,
    SelectShape? Shape = null,
    FreeComposition? Composition = null,
    IntoTarget? Into = null,
    Expression? Value = null,
    bool Distinct = false
)
{
    /// <summary>Where <c>one</c> stands, which asks for one row at most (114); null without the word.</summary>
    public LocationInfo? One { get; init; }

    /// <summary>Whether <see cref="Projection"/> is a member that <c>select one u.email</c> gives by itself (114).</summary>
    public bool IsMemberAlone { get; init; }

    /// <summary>Whether it names members, so that it is neither the row nor one value.</summary>
    public bool HasMembers => Composition is not null || Shape is not null || Projection.Count > 0;

    /// <summary>Whether it is the row itself.</summary>
    public bool IsOfTheRow => !HasMembers && Value is null;

    /// <summary>Every <c>into</c> of what is selected: its own, and those of the nodes of its shape.</summary>
    public IEnumerable<IntoTarget> Targets =>
        (Into is null ? [] : new[] { Into })
            .Concat(Shape is null ? [] : TargetsOf(Shape.Nodes))
            .Concat(TargetsOf(ComposedShapes));

    /// <summary>
    /// The members that a list or a shape names alone, which are no expressions: each is a column, or what an extension
    /// computes of the row (106).
    /// </summary>
    public IEnumerable<SelectedMember> NamedAlone =>
        Projection.Concat(Shape is null ? [] : NamedIn(Shape.Nodes));

    public IEnumerable<Expression> Expressions =>
        (Composition?.Members.Select(x => x.Value) ?? [])
            .Concat(Shape is null ? [] : ComputedMembers(Shape.Nodes))
            .Concat(ComposedShapes.SelectMany(x => ComputedMembers(x.Children)))
            .Concat(Value is null ? [] : [Value]);

    // The shapes written after items of maps (047) among the values of a composition.
    private EquatableArray<ShapeNode> ComposedShapes =>
        new([.. Composition?.Members.Select(x => x.Shape).OfType<ShapeNode>() ?? []]);

    private static IEnumerable<SelectedMember> NamedIn(EquatableArray<ShapeNode> nodes) =>
        nodes.SelectMany(x =>
            x is { IsRef: false, Value: null }
                ? [new SelectedMember(x.Name, x.Location)]
                : NamedIn(x.Children)
        );

    private static IEnumerable<Expression> ComputedMembers(EquatableArray<ShapeNode> nodes) =>
        nodes.SelectMany(x =>
            (x.Value is null ? [] : new[] { x.Value }).Concat(ComputedMembers(x.Children))
        );

    private static IEnumerable<IntoTarget> TargetsOf(EquatableArray<ShapeNode> nodes) =>
        nodes.SelectMany(x =>
            (x.Into is null ? [] : new[] { x.Into }).Concat(TargetsOf(x.Children))
        );
}

/// <summary>The <c>into</c> of a select or of a node of a shape: the type of the user that it builds (046).</summary>
/// <param name="TypeName">The type as it is written.</param>
/// <param name="Location">Where <c>into</c> is written.</param>
internal sealed record IntoTarget(string TypeName, LocationInfo Location);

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
internal sealed record CompositionMember(string Name, Expression Value, LocationInfo Location)
{
    /// <summary>The shape written after <see cref="Value"/>, which is one item of a map (047), or null.</summary>
    public ShapeNode? Shape { get; init; }
}

/// <summary>A member of the entity that a projection or a <c>returning</c> lists.</summary>
/// <param name="Name">The member name.</param>
/// <param name="Location">Where the list names it.</param>
internal sealed record SelectedMember(string Name, LocationInfo? Location)
{
    /// <summary>
    /// The path of one that a <c>returning</c> lists under a reference, as <c>o.shop.id</c>, which has the name of its last
    /// part; null for a member of the row itself.
    /// </summary>
    public NameExpression? Path { get; init; }

    /// <summary>It as it is written of the row with the alias.</summary>
    public string WrittenOf(string alias) => Path?.Path ?? $"{alias}.{Name}";
}

/// <summary>
/// A root-object select shape: <c>select alias { node, ref: { … } }</c> (009 US1). The result type is a
/// generated nested immutable record matching the shape.
/// </summary>
/// <param name="Nodes">The shape members, in source order.</param>
internal sealed record SelectShape(EquatableArray<ShapeNode> Nodes);

/// <summary>
/// One member of a shape: a scalar field (<see cref="IsRef"/> false), the shape of a reference or of a collection
/// (<see cref="IsRef"/> true, with its own <see cref="Children"/>), or one member of the elements of a collection
/// (<see cref="IsSingleMember"/>).
/// </summary>
/// <param name="Name">The field or reference name (bare, resolved against the node's entity).</param>
/// <param name="IsRef">Whether this is a nested reference shape.</param>
/// <param name="Children">The nested shape members (for a reference node).</param>
/// <param name="Location">Where the shape names it.</param>
/// <param name="Value">What a member that the shape computes holds, written as <c>name = value</c>.</param>
internal sealed record ShapeNode(
    string Name,
    bool IsRef,
    EquatableArray<ShapeNode> Children,
    LocationInfo Location,
    Expression? Value = null
)
{
    /// <summary>
    /// The one member that stands for each element of a collection, as written after <c>:</c>: a name, or the names of a
    /// path. Empty for every other node.
    /// </summary>
    public EquatableArray<string> Member { get; init; }

    /// <summary>Where each name of <see cref="Member"/> is written.</summary>
    public EquatableArray<LocationInfo> MemberLocations { get; init; }

    /// <summary>The <c>into</c> of the shape of a reference or of a collection (046), or null.</summary>
    public IntoTarget? Into { get; init; }

    /// <summary>Whether <see cref="Member"/> stands for the elements.</summary>
    public bool IsSingleMember => Member.Count > 0;
}

/// <summary>A declared query parameter.</summary>
/// <param name="Name">The parameter name.</param>
/// <param name="DslType">The GoodbQL type as written.</param>
/// <param name="ClrType">The mapped CLR type, or empty when unknown.</param>
/// <param name="IsList">Whether declared <c>List&lt;T&gt;</c>; the types are those of its values.</param>
internal sealed record QueryParameter(
    string Name,
    string DslType,
    string ClrType,
    bool IsList = false
)
{
    /// <summary>
    /// Where the type is written when it is no value type: then it names an entity, whose composite key the parameter
    /// holds (040). Null for every other parameter.
    /// </summary>
    public LocationInfo? EntityTypeLocation { get; init; }

    /// <summary>The module whose entity of that name the parameter holds a key of; null for any other parameter.</summary>
    public string? KeyModule { get; init; }

    /// <summary>The explicit target key parts written in <c>by (…)</c>, if any (086).</summary>
    public EquatableArray<ReferenceByPart> KeyParts { get; init; }

    /// <summary>Where <c>by</c> was written on this parameter, or null without <c>by (…)</c> (086).</summary>
    public LocationInfo? ByLocation { get; init; }

    /// <summary>Whether the parser already reported <c>ORM633</c> on this parameter's <c>by (…)</c> clause (086).</summary>
    public bool HasInvalidKeyClause { get; init; }

    /// <summary>Whether this parameter specifies an explicit <c>by (…)</c> key clause (086).</summary>
    public bool HasExplicitKey => KeyParts.Count > 0;

    /// <summary>The resolved C# key struct name (<c>&lt;Entity&gt;Key</c> or <c>&lt;Entity&gt;By&lt;Parts&gt;</c>), if keyed (086).</summary>
    public string? KeyTypeName { get; init; }

    /// <summary>
    /// The C# type of the user that the scalar it is declared with gives it (045), or null. <see cref="DslType"/> is
    /// then the base of the scalar.
    /// </summary>
    public CSharpType? CSharp { get; init; }

    /// <summary>The scalar that it is declared with, with a C# type or without, or null (092).</summary>
    public string? Scalar { get; init; }

    /// <summary>
    /// Whether declared <c>name: Type?</c> (052): the value may be missing. A clause of a query is left out then where
    /// its <c>when</c> names the parameter.
    /// </summary>
    public bool MayBeMissing { get; init; }

    /// <summary>What it is when the caller leaves it out (100), or null where the caller always says it.</summary>
    public ParameterDefault? Default { get; init; }

    /// <summary>Whether it is null when the caller leaves it out.</summary>
    public bool IsNullWhenLeftOut => Default is { IsNull: true };

    /// <summary>The declaration after the name, for a hover: the type, and the default if there is one.</summary>
    public string DeclaredAs =>
        Default is { IsRefused: false } value
            ? $"{TypeAsWritten} = {value.Written}"
            : TypeAsWritten;

    /// <summary>The type as the declaration says it, for a message.</summary>
    public string TypeAsWritten =>
        (IsList ? $"List<{Scalar ?? DslType}>" : Scalar ?? DslType)
        + (MayBeMissing ? "?" : string.Empty)
        + (
            KeyParts.Count > 0
                ? $" by ({string.Join(", ", KeyParts.Select(x => x.Part))})"
                : string.Empty
        );

    /// <summary>The <c>record</c> of the values, where it is of one (048).</summary>
    public string? Record { get; init; }

    /// <summary>Which collection of a <c>record</c> it holds, where that is no <c>List</c> (048).</summary>
    public ReferenceKind? RecordCollection { get; init; }

    /// <summary>Whether it is one record of the caller (055).</summary>
    public bool HoldsOneRecord => Record is not null && RecordCollection is null && !IsList;

    /// <summary>Whether it is a list of records, which an insert takes its rows from (055).</summary>
    public bool HoldsRecordList => Record is not null && RecordCollection is null && IsList;

    /// <summary>The type of the keys of a <c>Map</c> of a <c>record</c> (048).</summary>
    public string? RecordKey { get; init; }
}

/// <summary>An order-by term.</summary>
/// <param name="Key">What the rows are sorted by.</param>
/// <param name="Descending">Whether the term is descending.</param>
internal sealed record OrderTerm(Expression Key, bool Descending)
{
    /// <summary>The value of this key in the row that the page begins after (122), or null without one.</summary>
    public Expression? After { get; init; }
}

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
