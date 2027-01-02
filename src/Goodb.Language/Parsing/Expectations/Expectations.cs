using System.Collections.Generic;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing.Annotations;

namespace Goodb.SourceGeneration.Parsing.Expectations;

/// <summary>Something that a parser would take where the cursor stands.</summary>
internal abstract record Expectation;

/// <summary>Words of the language.</summary>
internal sealed record ExpectedWords(IReadOnlyList<string> Words) : Expectation;

/// <summary>The label of an argument, before its ':'.</summary>
internal sealed record ExpectedArgumentLabel(string Label) : Expectation;

/// <summary>The value of 'mode:' of a block 'atomic' (070).</summary>
internal sealed record ExpectedAtomicMode : Expectation;

/// <summary>Where the name of a type stands.</summary>
internal enum TypePlace
{
    Member,
    MemberElement,
    MemberKey,
    EntityMapKey,
    Parameter,
    ListElement,
    ParameterElement,
    ParameterKey,
    FunctionParameter,
    FunctionElement,
    FunctionKey,
    FunctionResult,
    ScalarBase,
    AliasType,
    AliasElement,
    AliasKey,
    SessionValue,

    /// <summary>The type that an <c>extension</c> extends (106).</summary>
    Extension,
}

/// <summary>The name of a type.</summary>
/// <param name="Place">Where it stands, which says what may stand there.</param>
/// <param name="Scalars">The scalars that the file has declared until there.</param>
internal sealed record ExpectedType(TypePlace Place, IReadOnlyList<ScalarTypeModel> Scalars)
    : Expectation
{
    /// <summary>For the key of a <c>Map</c>, the type of its elements where one is already written.</summary>
    public string? Element { get; init; }

    /// <summary>At <see cref="TypePlace.MemberElement"/>, whether a record may be the element (048).</summary>
    public bool TakesRecord { get; init; }

    /// <summary>At <see cref="TypePlace.ParameterElement"/>, whether the collection holds no record (048).</summary>
    public bool RefusesRecord { get; init; }

    /// <summary>
    /// At <see cref="TypePlace.MemberElement"/>, whether the collection is given a table of its own, which holds no
    /// entity (048).
    /// </summary>
    public bool HasTable { get; init; }

    /// <summary>The member whose type it is, at <see cref="TypePlace.Member"/>.</summary>
    public WrittenMember? Member { get; init; }

    /// <summary>Whether <c>by (…)</c> follows, allowing a keyless entity with an alternate key (086).</summary>
    public bool NamesItsKey { get; init; }
}

/// <summary>A member of an entity, by the names that are written.</summary>
internal sealed record WrittenMember(string Entity, string Name)
{
    /// <summary>Whether <c>@primary</c> follows its type, which only a value takes.</summary>
    public bool IsKey { get; init; }

    /// <summary>Whether <c>by (…)</c> follows, which may name the key of an entity without a primary one (086).</summary>
    public bool NamesItsKey { get; init; }
}

/// <summary>What <c>extending</c> takes.</summary>
/// <param name="Bases">The traits and abstract entities declared before.</param>
/// <param name="Written">Those already extended.</param>
internal sealed record ExpectedBase(IReadOnlyList<string> Bases, IReadOnlyList<string> Written)
    : Expectation
{
    /// <summary>The module that is written before the cursor with its <c>.</c>, if one is (049).</summary>
    public string? Module { get; init; }
}

/// <summary>The name of an annotation or of a rule inside <c>rules</c>.</summary>
/// <param name="Target">What it annotates; null where no declaration follows yet.</param>
/// <param name="Written">The annotations or rules that the declaration already has.</param>
/// <param name="Database">The word before the <c>::</c> that it follows, if it follows one.</param>
internal sealed record ExpectedAnnotation(
    AnnotationTarget? Target,
    IReadOnlyList<string> Written,
    string? Database
) : Expectation
{
    /// <summary>Whether completion is asked inside a <c>rules { ... }</c> block (without <c>@</c>).</summary>
    public bool IsRule { get; init; }
}

/// <summary>What <c>for:</c> of a policy takes (069).</summary>
internal sealed record ExpectedPolicyCommand : Expectation;

/// <summary>What <c>force:</c> of a policy takes (082).</summary>
internal sealed record ExpectedPolicyForce : Expectation;

/// <summary>What <c>force:</c> of <c>@postgres::column_type</c> takes (079): <c>true</c> or <c>false</c>.</summary>
internal sealed record ExpectedColumnTypeForce : Expectation;

/// <summary>What <c>@when_deleted(…)</c> takes (084, 086): <c>delete</c>, <c>null</c> or <c>restrict</c>.</summary>
internal sealed record ExpectedWhenDeleted : Expectation;

/// <summary>What <c>language:</c> of a check or partial index takes (061, 063).</summary>
/// <param name="AllowsSql">Whether <c>"sql"</c> is accepted there (false on scalars, where SQL checks are refused).</param>
internal sealed record ExpectedCheckLanguage(bool AllowsSql) : Expectation;

/// <summary>What <c>using:</c> of a PostgreSQL index takes (063).</summary>
internal sealed record ExpectedIndexAccessMethod : Expectation;

/// <summary>A member of an entity named by what is written about it: an argument of an annotation or an option.</summary>
/// <param name="Entity">The entity, as it is written.</param>
internal sealed record ExpectedMemberName(string Entity) : Expectation
{
    /// <summary>The names that an argument may be given there.</summary>
    public IReadOnlyList<string> ArgumentNames { get; init; } = [];

    /// <summary>The members that the key or the index has besides the one that is asked for.</summary>
    public IReadOnlyList<string> Written { get; init; } = [];

    /// <summary>
    /// Those of them that stand before it, whose columns a part of a reference may not bring again. One after it brings
    /// what the part has not.
    /// </summary>
    public IReadOnlyList<string> WrittenBefore { get; init; } = [];

    /// <summary>The members of an index whose columns it has already, so that one of them alone adds nothing (063).</summary>
    public IReadOnlyList<string> Brought { get; init; } = [];

    /// <summary>Whether only a named argument may follow what is written.</summary>
    public bool IsNamed { get; init; }

    /// <summary>Whether it is a member of a <c>@primary(…)</c> or a <c>@unique(…)</c>, which may be a part of one.</summary>
    public bool IsOfKey { get; init; }

    /// <summary>Whether it is a member of an <c>index(…)</c>, which may be a part of one too (096).</summary>
    public bool IsOfIndex { get; init; }

    /// <summary>Whether it is what the <c>include:</c> of an index keeps beside the key, which is a column.</summary>
    public bool IsIncluded { get; init; }

    /// <summary>Whether the call of a function may stand there, as a member of an index (101).</summary>
    public bool TakesCall { get; init; }

    /// <summary>Whether it is an argument of such a call, which is a value of the row.</summary>
    public bool IsOfCall { get; init; }

    /// <summary>Whether it stands inside a condition (<c>@check</c>, <c>@policy</c>, or <c>where:</c>).</summary>
    public bool IsInCondition { get; init; }

    /// <summary>The type that a function takes there, where it is an argument of one that a check calls (124).</summary>
    public string? ArgumentType { get; init; }

    /// <summary>
    /// What a check has before the <c>+</c> or the <c>-</c> that the cursor follows: after an instant only a duration
    /// stands (126).
    /// </summary>
    public Expression? AddedTo { get; init; }

    /// <summary>Whether the condition is of a check or of an index, which reads a part of a reference (096).</summary>
    public bool ReadsParts { get; init; }

    /// <summary>Whether it is what <c>@default</c> takes, which may be a call.</summary>
    public bool IsDefaultValue { get; init; }

    /// <summary>The resolved value type of the member whose default is being written, or null when unknown.</summary>
    public string? DefaultValueType { get; init; }

    /// <summary>Whether the member whose default is being written is optional (<c>?</c>).</summary>
    public bool IsDefaultNullable { get; init; }

    /// <summary>
    /// The written type name of a reference-shaped member whose default is being written, so completion can suppress
    /// default values when the type resolves to a declared entity.
    /// </summary>
    public string? DefaultReferenceType { get; init; }
}

/// <summary>What position inside <c>by (…)</c> completion is asked at (086).</summary>
internal enum ReferenceKeyPartPosition
{
    /// <summary>A member of the target key, as in <c>by (|)</c> or <c>by (tenant_id shared, |)</c>.</summary>
    TargetPart,

    /// <summary>After a target part, where <c>shared</c> may follow: <c>by (tenant_id |)</c>.</summary>
    AfterPart,

    /// <summary>After <c>reference.</c>, where the part of that reference stands: <c>by (year.|)</c>.</summary>
    DottedPart,

    /// <summary>After <c>shared</c>, where <c>with</c> may follow: <c>by (tenant_id shared |)</c>.</summary>
    AfterShared,

    /// <summary>After <c>shared with</c>, where a compatible member of the owner stands: <c>by (tenant_id shared with |)</c>.</summary>
    OwnerMember,
}

/// <summary>
/// What stands inside <c>by (…)</c> on a reference (086): a target key part, <c>shared</c>, <c>with</c>, or the owner
/// member that holds a shared part.
/// </summary>
/// <param name="Reference">The reference, and the entity that declares it.</param>
/// <param name="Target">The entity that it refers to, as it is written.</param>
/// <param name="Written">The parts written before the cursor.</param>
/// <param name="Position">Which position inside <c>by (…)</c> the cursor is at.</param>
internal sealed record ExpectedReferenceKeyPart(
    WrittenMember Reference,
    string Target,
    IReadOnlyList<ReferenceByPart> Written,
    ReferenceKeyPartPosition Position
) : Expectation
{
    /// <summary>
    /// The target part before the cursor; at <see cref="ReferenceKeyPartPosition.DottedPart"/>, the reference before its
    /// <c>.</c>.
    /// </summary>
    public string? Part { get; init; }

    /// <summary>Whether the reference is declared optional (<c>Target? by (…)</c>).</summary>
    public bool IsOptional { get; init; }
}

/// <summary>The name of an option of a collection.</summary>
internal sealed record ExpectedOption(ReferenceKind Kind) : Expectation
{
    /// <summary>What the collection says of its values (047); null for a collection of entities.</summary>
    public ReadValues? Values { get; init; }

    /// <summary>The type of the elements, where the collection has one that names members (048).</summary>
    public string? Element { get; init; }

    /// <summary>The options that stand before the cursor.</summary>
    public IReadOnlyList<string> Written { get; init; } = [];
}

/// <summary>A collection of values, which <c>from:</c> may read from an entity (047).</summary>
/// <param name="Element">The value type of its values.</param>
/// <param name="Key">The value type of the keys of a map.</param>
/// <param name="IsFromEntity">Whether it already says <c>from:</c> or <c>value:</c>.</param>
internal sealed record ReadValues(string Element, string? Key, bool IsFromEntity);

/// <summary>The entity that <c>from:</c> names.</summary>
internal sealed record ExpectedReadSource : Expectation;

/// <summary>The member that <c>value:</c> or <c>key:</c> names, of the entity of <c>from:</c>.</summary>
/// <param name="Entity">The entity, as it is written.</param>
/// <param name="Type">The value type that the member has to have.</param>
internal sealed record ExpectedReadValue(string Entity, string Type) : Expectation;

/// <summary>A value of the session (041), of the module of the file or of one that is written before it (123).</summary>
/// <param name="IsAfterPrefix">Whether <c>session.</c> is already written.</param>
internal sealed record ExpectedSessionValue(bool IsAfterPrefix) : Expectation
{
    /// <summary>The module that is written before <c>session.</c>, or null.</summary>
    public string? Module { get; init; }

    /// <summary>Whether <see cref="Module"/> and its point are written, and not yet the word <c>session</c>.</summary>
    public bool IsAfterModule { get; init; }

    /// <summary>The value type that the session value has to fit, or null when every session value is offered.</summary>
    public string? TargetType { get; init; }

    /// <summary>The written type name when a member was parsed as a reference, to suppress defaults on entity references.</summary>
    public string? DefaultReferenceType { get; init; }
}

/// <summary>What a query or a command reads or writes.</summary>
/// <param name="Scope">The names in scope.</param>
/// <param name="IsNested">Whether it may also be a collection of a row, as in a query in parentheses.</param>
internal sealed record ExpectedSource(CursorScope Scope, bool IsNested) : Expectation
{
    /// <summary>Whether it follows <c>also</c>, which takes a query in parentheses or the name of one (098).</summary>
    public bool IsOfQueries { get; init; }

    /// <summary>Whether a mutation writes to it, which it does to no view (099).</summary>
    public bool IsWritten { get; init; }

    /// <summary>Whether it is what a <c>refresh</c> reads again: a materialized view (099).</summary>
    public bool IsRefreshed { get; init; }

    /// <summary>Whether the query stands directly inside an aggregate function, where <c>let</c> collections are also sources (087).</summary>
    public bool IsAggregate { get; init; }

    /// <summary>Whether it is what <c>join</c> takes: an entity, or a path that begins at a row (120), and no query.</summary>
    public bool IsJoined { get; init; }
}

/// <summary>A member or a method after <c>value.</c></summary>
internal sealed record ExpectedMember(CursorScope Scope, Expression Receiver) : Expectation
{
    /// <summary>Whether it is on the way to the collection that a query reads.</summary>
    public bool IsOfSource { get; init; }

    /// <summary>Whether it is on the way to the reference or the collection that a <c>join</c> follows (120).</summary>
    public bool IsOfJoin { get; init; }

    /// <summary>The other side of the comparison that the member is one side of, as far as it is written.</summary>
    public Expression? ComparedWith { get; init; }

    /// <summary>The aggregate function whose whole argument is the path being written, or null (087).</summary>
    public AggregateKind? ArgumentOf { get; init; }

    /// <summary>The names that the list has, where the member would give its own to an item of it.</summary>
    public IReadOnlyCollection<string> Taken { get; init; } = [];

    /// <summary>Whether only what the row itself holds goes on: the parts of the key of a reference (#418).</summary>
    public bool IsOfTheRowAlone { get; init; }
}

/// <summary>
/// <c>as</c> after <c>value["key"]</c> when the receiver is a <c>Json</c> (089).
/// </summary>
internal sealed record ExpectedJsonCast(CursorScope Scope, ItemExpression Item) : Expectation;

/// <summary>The name of a time zone after <c>in zone</c> (093).</summary>
internal sealed record ExpectedTimeZone(CursorScope Scope) : Expectation;

/// <summary>One of the supported target types after <c>as</c> when reading a <c>Json</c> value (089).</summary>
internal sealed record ExpectedJsonValueType : Expectation;

/// <summary>The type that <c>as</c> gives a value that is not read inside a <c>Json</c> (092).</summary>
/// <param name="Scope">The names in scope.</param>
/// <param name="Value">The value.</param>
internal sealed record ExpectedCastType(CursorScope Scope, Expression Value) : Expectation;

/// <summary>The list that an insert takes its rows from, after <c>in</c> (055).</summary>
/// <param name="Lists">The parameters of the unit that are lists of records.</param>
internal sealed record ExpectedRecordList(IReadOnlyList<QueryParameter> Lists) : Expectation;

/// <summary>A value.</summary>
/// <param name="Scope">The names in scope.</param>
/// <param name="OpensQuery">Whether a query in parentheses may start here.</param>
internal sealed record ExpectedValue(CursorScope Scope, bool OpensQuery) : Expectation
{
    /// <summary>Whether only a name may be written, as the result of a query after <c>from</c>.</summary>
    public bool IsNameOnly { get; init; }

    /// <summary>Whether only the name of a parameter may be written, as after <c>skip</c> and <c>when</c>.</summary>
    public bool IsParameterOnly { get; init; }

    /// <summary>What the value is looked for in, where it is before <c>in</c> or an argument that is sought.</summary>
    public SearchedCollection? SoughtIn { get; init; }

    /// <summary>The type that the function of the language takes there (105), where it is an argument of one.</summary>
    public string? ArgumentType { get; init; }

    /// <summary>What the value is added to or taken from, as far as it is written: a duration is, where it is an instant (126).</summary>
    public Expression? AddedTo { get; init; }

    /// <summary>The member of the row of a command that the value is assigned to, whole or as an item of it.</summary>
    public AssignedMember? AssignedTo { get; init; }

    /// <summary>The other side of the comparison that the value is one side of, as far as it is written.</summary>
    public Expression? ComparedWith { get; init; }

    /// <summary>Whether what stands here follows <c>in</c>, where a value is a collection or nothing.</summary>
    public bool IsCollectionOnly { get; init; }

    /// <summary>What is before that <c>in</c>, which <c>zone</c> may follow when it is an instant (093).</summary>
    public Expression? SoughtBefore { get; init; }

    /// <summary>Whether built-in aggregate functions (<c>count</c>, <c>sum</c>, …) may be called here (087).</summary>
    public bool AllowsAggregates { get; init; }

    /// <summary>Those that may be called here over a query alone, where a write is read (104, 112).</summary>
    public IReadOnlyList<AggregateKind> AggregatesOfWrite { get; init; } = [];

    /// <summary>Whether a value of the session may be written.</summary>
    public bool HasSession { get; init; } = true;

    /// <summary>Whether <c>??</c> follows the value, so a nullable parameter may stand for a required member.</summary>
    public bool IsCoalesced { get; init; }

    /// <summary>
    /// Whether it is all that orders or picks rows, which a value that is the same for every row does not.
    /// </summary>
    public bool VariesByRow { get; init; }

    /// <summary>The names that the list has, where the value would give its own to an item of it.</summary>
    public IReadOnlyCollection<string> Taken { get; init; } = [];

    /// <summary>Whether <c>is null</c> or <c>is not null</c> follows it, which only what may be missing takes.</summary>
    public bool IsTestedForNull { get; init; }

    /// <summary>Whether a parameter that may be missing is refused, as no <c>when</c> can be written for it.</summary>
    public bool RefusesMissing { get; init; }

    /// <summary>Whether a <c>.</c> follows, so that the name is the start of a path.</summary>
    public bool StartsPath { get; init; }
}

/// <summary>What stands inside the parentheses of an aggregate function (087): <c>from</c> or a collection.</summary>
/// <param name="Scope">The names in scope.</param>
/// <param name="Kind">Which aggregate function is being written.</param>
/// <param name="AllowsQuery">Whether a query (<c>from …</c>) is allowed here (in queries, and for <c>any</c> and <c>all</c> in the <c>where</c> of a write).</param>
internal sealed record ExpectedAggregateArgument(
    CursorScope Scope,
    AggregateKind Kind,
    bool AllowsQuery
) : Expectation
{
    /// <summary>Whether a query is all that it takes, and no collection by its name (104).</summary>
    public bool IsQueryAlone { get; init; }
}

/// <summary>What the place of an expression says of it, which only a completion asks.</summary>
internal sealed record ExpressionPlace
{
    public static readonly ExpressionPlace Any = new();

    /// <summary>Whether it orders or picks rows, so that it has to differ from row to row.</summary>
    public bool VariesByRow { get; init; }

    /// <summary>Whether a <c>when</c> may follow it, for a parameter that may be missing.</summary>
    public bool MayBeGuarded { get; init; }

    /// <summary>The names that the list has, where it is an item of it without a name of its own.</summary>
    public IReadOnlyCollection<string> TakenNames { get; init; } = [];

    /// <summary>Whether it reads the row of a write, which holds of a reference its key alone (#418).</summary>
    public bool ReadsTheRowAlone { get; init; }
}

/// <summary>A member of the row of a command, which a value is assigned to.</summary>
/// <param name="Alias">The alias of the row.</param>
/// <param name="Member">The member.</param>
internal sealed record AssignedMember(string Alias, string Member)
{
    /// <summary>Whether the operator is <c>-=</c>, which takes the key of an item of a <c>Map</c>.</summary>
    public bool IsTakenAway { get; init; }

    /// <summary>The operator, or null where not the whole member is assigned: a part, an item, or what <c>??=</c> fills.</summary>
    public AssignmentOperator? WholeBy { get; init; }

    /// <summary>Key part path when assigning a part of a to-one reference, as <c>b.room.code = …</c> (086).</summary>
    public EquatableArray<string> PartPath { get; init; }
}

/// <summary>A collection that a value or a key is looked for in.</summary>
/// <param name="Receiver">The collection.</param>
/// <param name="IsForKey">Whether a key of it is looked for.</param>
/// <param name="IsOfItem">Whether it is the key of <c>map[…]</c>, and not what a function looks for.</param>
internal sealed record SearchedCollection(
    Expression Receiver,
    bool IsForKey,
    bool IsOfItem = false
);

/// <summary>The word <c>null</c>, assigned to a member of the row of a command (052).</summary>
/// <param name="Scope">The names in scope.</param>
/// <param name="Alias">The alias of the row.</param>
/// <param name="Member">The member.</param>
internal sealed record ExpectedNull(CursorScope Scope, string Alias, string Member) : Expectation;

/// <summary>What a row lock is written with (059), which a project of SQLite alone has none of.</summary>
/// <param name="Scope">The names in scope.</param>
/// <param name="Words">What may be written, each a word or more.</param>
/// <param name="Clauses">The clauses before it, whose aggregates leave no row to lock.</param>
internal sealed record ExpectedRowLock(
    CursorScope Scope,
    IReadOnlyList<string> Words,
    IReadOnlyList<QueryClause> Clauses
) : Expectation;

/// <summary>The row that a row lock names, or a reference on the way to it (121).</summary>
/// <param name="Scope">The names in scope.</param>
/// <param name="Path">What is written of it so far; empty where the row itself is asked for.</param>
/// <param name="Locked">The rows that the locks before it name.</param>
/// <param name="Clauses">The clauses before it, whose aggregates leave no row to lock.</param>
internal sealed record ExpectedLockedRow(
    CursorScope Scope,
    IReadOnlyList<NameSegment> Path,
    IReadOnlyList<string> Locked,
    IReadOnlyList<QueryClause> Clauses
) : Expectation;

/// <summary>The name of a function after <c>module.</c> or <c>module::</c>.</summary>
/// <param name="Module">The module, as it is written.</param>
internal sealed record ExpectedFunction(string Module) : Expectation
{
    /// <summary>The value type of the member whose <c>@default</c> calls it, or null when every function is offered.</summary>
    public string? DefaultValueType { get; init; }

    /// <summary>Whether that member is optional (<c>?</c>).</summary>
    public bool IsDefaultNullable { get; init; }

    /// <summary>The written type name when a member was parsed as a reference, to suppress defaults on entity references.</summary>
    public string? DefaultReferenceType { get; init; }

    /// <summary>Whether an index calls it over its members (101).</summary>
    public bool IsOfIndex { get; init; }

    /// <summary>Whether a <c>@default</c> calls it.</summary>
    public bool IsOfDefault { get; init; }
}

/// <summary>A function of the language that a <c>check</c> calls (124).</summary>
/// <param name="IsAfterPrefix">Whether <c>std.</c> is already written.</param>
internal sealed record ExpectedCheckFunction(bool IsAfterPrefix) : Expectation
{
    /// <summary>The type that the function takes there, where it is an argument of another.</summary>
    public string? ArgumentType { get; init; }

    /// <summary>What stands before the <c>+</c> or the <c>-</c> that the cursor follows, or null.</summary>
    public Expression? AddedTo { get; init; }

    /// <summary>The entity whose members the check reads, known once its declaration is.</summary>
    public string? Entity { get; init; }

    /// <summary>The type of <c>value</c> in the check of a scalar, or null.</summary>
    public string? ScalarType { get; init; }
}

/// <summary>The call of a function that gives nothing, where a command of a mutation starts (110).</summary>
internal sealed record ExpectedCommandCall : Expectation;

/// <summary>A member of the shape of a selection.</summary>
/// <param name="Scope">The names in scope.</param>
/// <param name="Path">
/// The row, then the members whose shapes hold this one; in the shape of an item, the members alone.
/// </param>
/// <param name="Written">The members that the shape already has, those after the cursor included.</param>
internal sealed record ExpectedShapeMember(
    CursorScope Scope,
    IReadOnlyList<string> Path,
    ICollection<string> Written
) : Expectation
{
    /// <summary>Whether one member is named after <c>:</c>, which takes a value of each element and no shape.</summary>
    public bool IsAlone { get; init; }

    /// <summary>Whether the shape is that of the elements of a collection, as that of a query in parentheses is.</summary>
    public bool IsOfElements { get; init; }

    /// <summary>The value that names the item that the outermost shape is of (047); null in the shape of a row.</summary>
    public Expression? Item { get; init; }

    /// <summary>Whether what follows the word opens what is taken of a reference already.</summary>
    public bool IsOpened { get; init; }
}

/// <summary>What the members of the row of a list are written for.</summary>
internal enum RowMemberUse
{
    Selection,

    /// <summary>
    /// The members of the <c>select</c> of a query, where a to-one reference may stand for its key, as none may in a
    /// <c>returning</c>, and so may the values that are read from the rows of another entity.
    /// </summary>
    Projection,

    /// <summary>Those of a query in a member or over a group, which reads no values from other rows.</summary>
    NestedProjection,

    /// <summary>
    /// Those of the query of a view and of distinct rows: values that are no collection, and to-one references, which
    /// are as many columns as their key has.
    /// </summary>
    ColumnProjection,

    /// <summary>Those of a query that is a source, or that is only counted or tested: values alone.</summary>
    ValueProjection,

    /// <summary>
    /// Those of distinct rows that are a source or are counted, which are told apart by columns: values that are no
    /// collection.
    /// </summary>
    DistinctValueProjection,

    /// <summary>The one member that a <c>returning</c> gives where there may be no row, which is not an optional one.</summary>
    LoneSelection,
    Insert,
    Update,
    ConflictKey,

    /// <summary>The <c>update</c> of a conflict, which is not written its key.</summary>
    ConflictUpdate,

    /// <summary>After an <c>overwrite</c> that stands where none may, which no member follows.</summary>
    MisplacedOverwrite,

    /// <summary>After <c>overwrite</c>, which stands before what the database or Goodb fills.</summary>
    Overwrite,
}

/// <summary>A member of the row of a command, in one of its lists.</summary>
/// <param name="Scope">The names in scope.</param>
/// <param name="Alias">The alias of the row.</param>
/// <param name="Use">What the list is.</param>
/// <param name="IsQualified">Whether <c>alias.</c> is already written.</param>
/// <param name="Written">The members that the list already has, those after the cursor included.</param>
internal sealed record ExpectedRowMember(
    CursorScope Scope,
    string Alias,
    RowMemberUse Use,
    bool IsQualified,
    ICollection<string> Written
) : Expectation
{
    /// <summary>
    /// The members that the insert writes after <c>overwrite</c>, for a conflict key; null when the insert block is not
    /// written yet.
    /// </summary>
    public IReadOnlyList<string>? Overwritten { get; init; }

    /// <summary>The members of <c>matched by</c>, for what is updated after it.</summary>
    public IReadOnlyList<string> Key { get; init; } = [];

    /// <summary>Whether the list is of the query of a view, or of one inside it.</summary>
    public bool IsOfView { get; init; }
}

/// <summary>The block of an <c>insert</c>, where its <c>{</c> is not written yet.</summary>
internal sealed record ExpectedInsertBody(CursorScope Scope, string Alias) : Expectation;

/// <summary>An own key part of a to-one reference in an assignment, as <c>b.room.| = code</c> (086).</summary>
/// <param name="Scope">The names in scope.</param>
/// <param name="Alias">The alias of the row being written.</param>
/// <param name="Reference">The to-one reference name.</param>
/// <param name="Written">Targets already written in the assignment block.</param>
internal sealed record ExpectedReferenceAssignmentPart(
    CursorScope Scope,
    string Alias,
    string Reference,
    ICollection<string> Written
) : Expectation
{
    /// <summary>The members of <c>matched by</c>, for what is updated after it; null in any other block.</summary>
    public IReadOnlyList<string>? Key { get; init; }
}
