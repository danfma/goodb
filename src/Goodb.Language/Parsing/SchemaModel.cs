using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>Parsed + validated schema for one GoodbQL file. Equatable for pipeline caching.</summary>
/// <param name="ModuleName">The declared module (maps to the DB schema; part of the namespace).</param>
/// <param name="FilePath">The schema file path (used to derive the generated namespace, FR-046).</param>
/// <param name="Entities">The declared entities, in source order.</param>
/// <param name="Diagnostics">Syntax/validation diagnostics collected while building the model.</param>
/// <param name="ModuleSchema">The database schema that <c>@schema</c> gives the module, or none.</param>
internal sealed record SchemaModel(
    string ModuleName,
    string FilePath,
    EquatableArray<EntityModel> Entities,
    EquatableArray<DiagnosticInfo> Diagnostics,
    string? ModuleSchema = null
)
{
    /// <summary>Whether the schema is free of error-severity diagnostics and safe to emit.</summary>
    public bool IsValid => Diagnostics.Count == 0;
}

/// <summary>The standard-library kind of a constraint (Feature 012, EdgeQL-inspired).</summary>
internal enum ConstraintKind
{
    Primary,
    Concurrency,
    Unique,
    Check,
    OneOf,
    Max,
    Min,
    MaxExclusive,
    MinExclusive,
    MaxLength,
    MinLength,
    Length,
    Range,
    Regex,
}

/// <summary>One argument of a constraint.</summary>
/// <param name="Value">The literal value as written (string content without quotes, or number/bool text).</param>
/// <param name="IsString">Whether the value came from a string literal (so SQL rendering quotes it).</param>
internal sealed record ConstraintArg(string Value, bool IsString = false);

/// <summary>
/// A declared constraint (Feature 012), written as an annotation of a member, a scalar or an entity,
/// e.g. <c>@unique(name: "users_email_key")</c>, <c>@range(0, 130)</c>, <c>@unique(a, b)</c>,
/// <c>@check(start &lt;= end)</c>.
/// </summary>
/// <param name="Kind">The standard-library constraint kind.</param>
/// <param name="Args">Positional arguments; empty for zero-arg constraints.</param>
/// <param name="Targets">Member names for an entity-level <c>@primary(…)</c> or <c>@unique(…)</c>; empty for member-level.</param>
/// <param name="Check">The expression of a <c>@check</c>; null otherwise.</param>
/// <param name="SqlName">Explicit SQL constraint name from <c>name:</c>; null ⇒ deterministic default.</param>
/// <param name="Location">Source location (for diagnostics).</param>
internal sealed record ConstraintModel(
    ConstraintKind Kind,
    EquatableArray<ConstraintArg> Args,
    EquatableArray<string> Targets,
    Expression? Check,
    string? SqlName,
    LocationInfo Location
);

/// <summary>
/// A custom scalar type (Feature 012 US4): <c>scalar Name extending Base;</c>.
/// A member typed with the scalar becomes a value property of <paramref name="BaseDslType"/> that
/// inherits the scalar's <paramref name="Constraints"/>. Resolved at parse time (no distinct CLR type).
/// </summary>
/// <param name="Name">The scalar type name (e.g. <c>Username</c>).</param>
/// <param name="BaseDslType">The base GoodbQL value type it extends (e.g. <c>str</c>).</param>
/// <param name="Constraints">Constraints carried by the scalar, applied to every member of this type.</param>
/// <param name="Location">Source location (for diagnostics).</param>
internal sealed record ScalarTypeModel(
    string Name,
    string BaseDslType,
    EquatableArray<ConstraintModel> Constraints,
    LocationInfo Location
);

/// <summary>A declared entity.</summary>
/// <param name="Name">The entity (type) name.</param>
/// <param name="Properties">Scalar/value properties, in source order.</param>
/// <param name="References">Relationship references, in source order.</param>
/// <param name="NameOverride">Explicit database table name (<c>@table</c>); overrides the convention (FR-054).</param>
/// <param name="IsAbstract">Whether the entity is abstract (emits no table; Feature 012 US5).</param>
/// <param name="Extends">Base entity names this entity extends/composes (Feature 012 US5).</param>
/// <param name="Constraints">Entity-level constraints (multi-field / <c>check</c>; Feature 012 US2).</param>
/// <param name="SchemaOverride">The database schema that its <c>@table</c> gives the entity, or none: then it is that of its module.</param>
/// <param name="NameLocation">Where the entity is named.</param>
internal sealed record EntityModel(
    string Name,
    EquatableArray<PropertyModel> Properties,
    EquatableArray<ReferenceModel> References,
    string? NameOverride = null,
    bool IsAbstract = false,
    EquatableArray<string> Extends = default,
    EquatableArray<ConstraintModel> Constraints = default,
    string? SchemaOverride = null,
    LocationInfo? NameLocation = null
);

/// <summary>A declared value property.</summary>
/// <param name="Name">The GoodbQL property name.</param>
/// <param name="DslType">The GoodbQL value type as written (e.g. <c>str</c>).</param>
/// <param name="ClrType">The mapped CLR type (e.g. <c>string</c>), or empty when the type is unknown.</param>
/// <param name="IsNullable">Whether the property is nullable (declared with a trailing <c>?</c>).</param>
/// <param name="IsPrimary">Whether the property is part of the primary key.</param>
/// <param name="IsConcurrency">Whether the property is the optimistic-concurrency token.</param>
/// <param name="NameOverride">Resolved database column name (from <c>@column</c>); overrides the convention (FR-054).</param>
/// <param name="Constraints">Member-level constraints from the annotations of the member and of its scalar.</param>
/// <param name="NameLocation">Where the member is named.</param>
internal sealed record PropertyModel(
    string Name,
    string DslType,
    string ClrType,
    bool IsNullable,
    bool IsPrimary,
    bool IsConcurrency,
    string? NameOverride = null,
    EquatableArray<ConstraintModel> Constraints = default,
    LocationInfo? NameLocation = null
)
{
    /// <summary>Whether the database fills the column at the insert (<c>@generated</c>).</summary>
    public bool IsGenerated { get; init; }

    /// <summary>The value of <c>@default</c>, or null without one.</summary>
    public MemberDefault? Default { get; init; }

    /// <summary>Who writes the member when a command does not.</summary>
    public MemberFill Fill =>
        IsGenerated ? MemberFill.Database
        : IsConcurrency ? MemberFill.Version
        : Default is not null ? MemberFill.Default
        : MemberFill.None;
}

/// <summary>The value of a <c>@default</c>, or of the <c>=</c> of a migration (031), as written.</summary>
/// <param name="Text">The content of a text, or the number or word.</param>
/// <param name="IsString">Whether it was written in quotes.</param>
/// <param name="IsNow">Whether it is <c>std::now()</c>.</param>
/// <param name="Location">Where the annotation stands, or the value of the <c>=</c>.</param>
internal sealed record MemberDefault(string Text, bool IsString, bool IsNow, LocationInfo Location);

/// <summary>The kind of relationship reference (FR-049): single, or an NHibernate collection.</summary>
internal enum ReferenceKind
{
    /// <summary>Single reference → <c>Ref&lt;T&gt;</c>.</summary>
    Ref,

    /// <summary>Unordered, unique → <c>RefSet&lt;T&gt;</c>.</summary>
    Set,

    /// <summary>Ordered → <c>RefList&lt;T&gt;</c>.</summary>
    List,

    /// <summary>Unordered, duplicates allowed → <c>RefBag&lt;T&gt;</c>.</summary>
    Bag,

    /// <summary>Keyed → <c>RefMap&lt;TKey,TValue&gt;</c>.</summary>
    Map,
}

/// <summary>
/// A declared relationship reference (syntax: <c>name: Target[?]</c> | <c>name: Set/List/Bag/Map&lt;…&gt;</c>,
/// FR-047/FR-049).
/// </summary>
/// <param name="Name">The GoodbQL reference name.</param>
/// <param name="TargetEntity">The target entity name.</param>
/// <param name="Kind">The reference kind (single or a collection).</param>
/// <param name="KeyType">For <see cref="ReferenceKind.Map"/>, the DSL key type; otherwise <see langword="null"/>.</param>
/// <param name="IsRequired">For a single ref: required (bare) vs optional (<c>Target?</c>). Collections are optional.</param>
/// <param name="TargetLocation">Source location of the target entity name (for located diagnostics).</param>
/// <param name="NameOverride">The column of a single ref, from <c>@column</c>; null ⇒ <c>&lt;ref&gt;_id</c>.</param>
/// <param name="NameLocation">Where the member is named.</param>
internal sealed record ReferenceModel(
    string Name,
    string TargetEntity,
    ReferenceKind Kind,
    string? KeyType,
    bool IsRequired,
    LocationInfo TargetLocation,
    string? NameOverride = null,
    LocationInfo? NameLocation = null
)
{
    /// <summary>The <c>order:</c> of a <c>List</c>; null without one.</summary>
    public CollectionOrder? Order { get; init; }

    /// <summary>The <c>index:</c> of a <c>List</c>; null without one.</summary>
    public CollectionIndex? Index { get; init; }

    /// <summary>The <c>start:</c> beside an <c>index:</c>; null without one.</summary>
    public CollectionStart? Start { get; init; }

    /// <summary>
    /// The members that order the elements in a read: the one of <c>index:</c>, ascending, or those of <c>order:</c>;
    /// null without either.
    /// </summary>
    public IReadOnlyList<OrderMember>? ReadingOrder =>
        Index is { } index ? [new OrderMember(index.Member, Descending: false)] : Order?.Members;

    /// <summary>The <c>key:</c> of a collection; null without one.</summary>
    public CollectionKey? Key { get; init; }

    /// <summary>The <c>owner:</c> of a collection; null without one.</summary>
    public CollectionOwner? Owner { get; init; }

    /// <summary>Whether an option was written and refused, which may be the one the collection needs.</summary>
    public bool IsOptionRefused { get; init; }
}

/// <summary>The order of a <c>List</c>.</summary>
/// <param name="Members">The members of the element, the first deciding first.</param>
/// <param name="Location">Where the option stands.</param>
internal sealed record CollectionOrder(EquatableArray<OrderMember> Members, LocationInfo Location);

/// <summary>One member of <c>order:</c>.</summary>
/// <param name="Name">The member of the element.</param>
/// <param name="Descending">Whether <c>desc</c> follows it.</param>
internal sealed record OrderMember(string Name, bool Descending);

/// <summary>The member that keeps the position of the elements of a <c>List</c>.</summary>
/// <param name="Member">The member of the element.</param>
/// <param name="Location">Where the option stands.</param>
internal sealed record CollectionIndex(string Member, LocationInfo Location);

/// <summary>The first position of a list, as written: a whole number, with its sign.</summary>
/// <param name="Constant">The digits.</param>
/// <param name="Location">Where the option stands.</param>
internal sealed record CollectionStart(string Constant, LocationInfo Location)
{
    /// <summary>The number, or null when no position could hold it.</summary>
    public long? Value =>
        long.TryParse(
            Constant,
            System.Globalization.NumberStyles.AllowLeadingSign,
            System.Globalization.CultureInfo.InvariantCulture,
            out var value
        )
            ? value
            : null;
}

/// <summary>The key of a collection.</summary>
/// <param name="Member">The member of the element.</param>
/// <param name="Location">Where the option stands.</param>
internal sealed record CollectionKey(string Member, LocationInfo Location);

/// <summary>The <c>owner:</c> of a collection.</summary>
/// <param name="Member">The reference of the element that points back.</param>
/// <param name="Location">Where the option stands.</param>
internal sealed record CollectionOwner(string Member, LocationInfo Location);
