namespace Goodb.SourceGeneration.Names;

/// <summary>What a name written in a file with entities and units is the name of.</summary>
internal enum NameKind
{
    Module,
    Group,
    Query,
    Mutation,
    Entity,
    Trait,
    Scalar,

    /// <summary>A <c>record</c>, which says the members of the items of a collection (048).</summary>
    Record,
    Alias,
    ValueType,
    CollectionType,

    /// <summary>A property or a reference of an entity.</summary>
    Member,

    /// <summary>What a value has without its being declared, as the <c>Length</c> of a text.</summary>
    BuiltinMember,
    Parameter,
    Let,

    /// <summary>A name that <c>with</c> gives to what a command returns.</summary>
    Binding,
    RowAlias,

    /// <summary>The alias introduced by <c>group … by … into g</c> (087).</summary>
    GroupAlias,

    /// <summary>A key declared by <c>by</c> on a group and read as <c>g.key</c> (087).</summary>
    GroupKey,

    /// <summary>A member of the result of a query that the query itself names.</summary>
    ResultMember,

    /// <summary>A type of the project's own code, after <c>into</c>.</summary>
    RecordType,
    Method,

    /// <summary>A function of a library, as <c>now</c>.</summary>
    Function,

    /// <summary>A built-in aggregate function, as <c>count</c> or <c>sum</c> (087).</summary>
    AggregateFunction,

    /// <summary>A function of the database, which a module declares.</summary>
    DatabaseFunction,

    /// <summary>A function that a module writes in GoodbQL (103).</summary>
    WrittenFunction,

    /// <summary>A member that an <c>extension</c> computes of a value (106).</summary>
    ComputedMember,

    /// <summary>The database before a <c>::</c>, as <c>postgres</c>.</summary>
    Database,

    /// <summary>The name of an extension of the database (043).</summary>
    Extension,
    Annotation,

    /// <summary>The label of an argument of an annotation.</summary>
    ArgumentName,

    /// <summary>A word of the options of a collection, as <c>order</c> and <c>key</c>.</summary>
    CollectionOption,

    /// <summary>The word <c>atomic</c> of a block, whose hover says what its mode sends (070).</summary>
    AtomicBlock,

    /// <summary>The word <c>as</c> when reading a typed value inside a <c>Json</c> document (089).</summary>
    JsonCast,

    /// <summary>The word <c>zone</c> of <c>in zone</c> (093).</summary>
    InZone,

    /// <summary>The word <c>as</c> when it says another type for a value (092).</summary>
    ValueCast,

    /// <summary>A value that a session of a module holds, and its use as <c>session.name</c>.</summary>
    SessionValue,

    /// <summary>The <c>rules</c> block at the end of an entity or trait body (085).</summary>
    Rules,

    /// <summary>The keyword of a rule inside a <c>rules</c> block (085).</summary>
    Rule,
}
