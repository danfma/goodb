using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Parsing.DatabaseExtensions;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Parsing.Records;
using Goodb.SourceGeneration.Parsing.Sessions;
using Goodb.SourceGeneration.Parsing.TypeExtensions;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Schema;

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
    /// <summary>The <c>record</c> declarations of the file (048).</summary>
    public EquatableArray<RecordModel> Records { get; init; } = new([]);

    /// <summary>The functions of the database that the file declares (042).</summary>
    public EquatableArray<DatabaseFunction> Functions { get; init; } = new([]);

    /// <summary>
    /// The functions written in GoodbQL that the defaults and the indexes of the file call (103), as <c>module.name</c>: none
    /// is called there, which is told of them.
    /// </summary>
    public EquatableArray<string> WrittenFunctionsCalled { get; init; } = new([]);

    /// <summary>
    /// The functions that the file writes in GoodbQL (103), apart from the others: no table and no migration knows of them.
    /// </summary>
    public EquatableArray<WrittenFunction> WrittenFunctions { get; init; } = new([]);

    /// <summary>
    /// The functions of the module of the file, whichever file declares them, which a <c>@default</c> calls (066). Set once
    /// every file is read (<c>ModuleFunctions</c>).
    /// </summary>
    public EquatableArray<DatabaseFunction> ModuleFunctions { get; init; } = new([]);

    /// <summary>
    /// The functions of other modules that a <c>@default</c> of an entity of the file calls
    /// (072), each with its module; given as <see cref="ModuleFunctions"/> is.
    /// </summary>
    public EquatableArray<FunctionOfModule> FunctionsOfOtherModules { get; init; } = new([]);

    /// <summary>The extensions of the database that the file declares (043).</summary>
    public EquatableArray<DatabaseExtension> Extensions { get; init; } = new([]);

    /// <summary>The types that the file gives computed members (106), which serve the whole project.</summary>
    public EquatableArray<TypeExtension> TypeExtensions { get; init; } = new([]);

    /// <summary>The names of the scalars that the file declares.</summary>
    public EquatableArray<string> Scalars { get; init; } = new([]);

    /// <summary>
    /// The views that the file declares (099), without their members: those come from what their queries select, once every
    /// entity is known (<c>ViewResolution</c>).
    /// </summary>
    public EquatableArray<EntityModel> Views { get; init; } = new([]);

    /// <summary>What the rules still need of the file; null once it is linked and held to them.</summary>
    public PendingValidation? Unvalidated { get; init; }

    /// <summary>Where the module is named; null when the file names none.</summary>
    public LocationInfo? ModuleLocation { get; init; }

    /// <summary>
    /// Whether something of the file is left out for naming an alias or a trait that is reported in another place (035).
    /// </summary>
    public bool LeavesMembersOut { get; init; }

    /// <summary>
    /// The entities of the file that were declared before it, which are reported there and have no table here. The others
    /// may still refer to them.
    /// </summary>
    public EquatableArray<EntityModel> Repeated { get; init; }

    /// <summary>The session values of the module of the file (041), whichever file declares them.</summary>
    public EquatableArray<SessionValueModel> Sessions { get; init; } = new([]);

    /// <summary>
    /// The session values that the module may read (123): <see cref="Sessions"/>, and those of every other module, which
    /// name theirs.
    /// </summary>
    public EquatableArray<SessionValueModel> SeenSessions { get; init; } = new([]);

    /// <summary>
    /// The entities of other files that the references of this one reach (049), and those they are read through; without
    /// the places where they are written, so that a build reads nothing again when they move.
    /// </summary>
    public EquatableArray<EntityModel> Reached { get; init; }

    /// <summary>
    /// What takes a name among the entities: these, the templates too, and the views (099). Who reads rows asks for
    /// <see cref="ReadByName"/>.
    /// </summary>
    public IEnumerable<EntityModel> Declared => Entities.Concat(Views);

    /// <summary>
    /// What has its columns declared by the file: the entities with a table, and each <c>external view</c> (099), which is
    /// handled as an external table is. A template has no table, and the columns of a <c>view</c> come from its query.
    /// </summary>
    public IEnumerable<EntityModel> Tables => Entities.Where(x => !x.IsTemplate);

    /// <summary>What a unit may read by its name, and has a class: <see cref="Tables"/> and the views (099).</summary>
    public IEnumerable<EntityModel> ReadByName => Tables.Concat(Views);

    /// <summary>
    /// The entities of the file that a reference may lead to, templates among them, for who puts the files of a project
    /// together; a view of either kind is none (099). <see cref="Reachable"/> is what one file reaches.
    /// </summary>
    public IEnumerable<EntityModel> Referable => Entities.Where(x => !x.IsView);

    /// <summary>The entities that a reference of the file may reach, of which a view is none (099).</summary>
    public IReadOnlyList<EntityModel> Reachable =>
        [.. Entities.Concat(Repeated).Concat(Reached).Where(x => !x.IsView)];

    /// <summary>Whether the schema is free of error-severity diagnostics and safe to emit.</summary>
    public bool IsValid => Diagnostics.Count == 0 && !LeavesMembersOut;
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
)
{
    /// <summary>The trait that declares it, or null (035).</summary>
    public string? Trait { get; init; }

    /// <summary>The scalar that a member has it from, or null where it is written on the member or in the rules.</summary>
    public string? Scalar { get; init; }

    /// <summary>The SQL of a <c>@check</c> with <c>language: "sql"</c> (061), which then has no <see cref="Check"/>.</summary>
    public CheckSql? Sql { get; init; }

    /// <summary>The one database that holds it, or <see langword="null"/> when every one does.</summary>
    public DatabaseName? Database { get; init; }

    /// <summary>
    /// Whether it is meant for the rows of every tenant (118). It turns off the warning that it crosses them, and is an
    /// error where there is none to turn off; the SQL and the name are the same.
    /// </summary>
    public bool IsAcrossTenants { get; init; }

    /// <summary>Whether a message names it without <c>@</c>, as a rule of an entity is written (085).</summary>
    public bool IsNamedAsRule { get; init; }

    /// <summary>Where each of <see cref="Targets"/> stands; none where no file says it.</summary>
    public EquatableArray<LocationInfo> TargetLocations { get; init; } = new([]);

    /// <summary>The parts of references that it names, in its members and in a condition of GoodbQL (040, 096).</summary>
    public IEnumerable<string> NamedParts =>
        Targets
            .Where(x => PartName.PartOf(x) is not null)
            .Concat(PartName.ReadBy(Check))
            .Distinct();
}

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
)
{
    /// <summary>The PostgreSQL type of the column of a member of this type (044).</summary>
    public DatabaseColumnType? ColumnType { get; init; }

    /// <summary>The size that the base of it says (079), or null.</summary>
    public TypeSize? Size { get; init; }

    /// <summary>The C# type that <c>@csharp</c> gives the members (045), or null.</summary>
    public CSharpType? CSharp { get; init; }
}

/// <summary>A declared entity.</summary>
/// <param name="Name">The entity (type) name.</param>
/// <param name="Properties">Scalar/value properties, in source order.</param>
/// <param name="References">Relationship references, in source order.</param>
/// <param name="NameOverride">Explicit database table name (<c>@table</c>); overrides the convention (FR-054).</param>
/// <param name="Kind">Whether it is a table, or a template of members: an abstract entity or a trait.</param>
/// <param name="Extends">The names this declaration extends/composes (012 US5, 035).</param>
/// <param name="Constraints">Entity-level constraints (multi-field / <c>check</c>; Feature 012 US2).</param>
/// <param name="SchemaOverride">The database schema that its <c>@table</c> gives the entity, or none: then it is that of its module.</param>
/// <param name="NameLocation">Where the entity is named.</param>
internal sealed record EntityModel(
    string Name,
    EquatableArray<PropertyModel> Properties,
    EquatableArray<ReferenceModel> References,
    string? NameOverride = null,
    EntityKind Kind = EntityKind.Concrete,
    EquatableArray<string> Extends = default,
    EquatableArray<ConstraintModel> Constraints = default,
    string? SchemaOverride = null,
    LocationInfo? NameLocation = null
)
{
    /// <summary>The indexes of the entity (063), those that its members declare among them.</summary>
    public EquatableArray<IndexModel> Indexes { get; init; } = new([]);

    /// <summary>
    /// The unique indexes that <c>matched by</c> names by their members: none with a call (101), which holds rows apart by
    /// more than the values of the members.
    /// </summary>
    public IEnumerable<IndexModel> UniqueIndexesOverMembers =>
        Indexes.Where(x => x.IsUnique && !x.HasExpression);

    /// <summary>
    /// Whether a broken alias or a refused trait left out a member of it, its own or an inherited one (035).
    /// </summary>
    public bool LacksMembers { get; init; }

    /// <summary>
    /// The computed members that its table keeps (116), each as its column. They are no member of its type, so that what
    /// reads or writes the whole entity has none of them; <see cref="Schema.KeptMembers.WithKeptColumns"/> has them as its
    /// table does.
    /// </summary>
    public EquatableArray<PropertyModel> KeptMembers { get; init; } = new([]);

    /// <summary>The policies it declares and inherits (041), which are one policy in the database.</summary>
    public EquatableArray<PolicyModel> Policies { get; init; } = new([]);

    /// <summary>The module that declares it (049); null where the entities of one module stand alone.</summary>
    public string? Module { get; init; }

    /// <summary>The database schema that <c>@schema</c> gives its module, or none.</summary>
    public string? ModuleSchema { get; init; }

    /// <summary>
    /// The file that declares it, kept on entities reached from another file so a <c>record</c> may name their key type
    /// in its namespace (049, 055); null elsewhere.
    /// </summary>
    public string? DeclaredIn { get; init; }

    /// <summary>Whether its table is of another project, so that nothing creates, alters or drops it (049).</summary>
    public bool IsExternal { get; init; }

    /// <summary>What makes it a view (099), which is read as an entity is and has no table; null for every other.</summary>
    public ViewModel? View { get; init; }

    public bool IsView => View is not null;

    /// <summary>Whether it is a view that something else makes, so that its members are declared (099).</summary>
    public bool IsExternalView => IsExternal && IsView;

    /// <summary>The word that a message says what it is with.</summary>
    public string Noun => IsView ? "view" : "entity";

    /// <summary>For the table of a collection, the policies of its owner, which its rows are held by (048).</summary>
    public EquatableArray<PolicyModel> OwnerPolicies { get; init; } = new([]);

    /// <summary>The collections that have a table of their own, which are no member of its type (048).</summary>
    public EquatableArray<TableCollectionModel> Collections { get; init; } = new([]);

    /// <summary>
    /// For the table of a collection, the name of the entity that has the collection; null for every entity that is
    /// declared (048).
    /// </summary>
    public string? CollectionOwner { get; init; }

    /// <summary>The name of the <c>record</c> of the items of the table of a collection (048).</summary>
    public string? Record { get; init; }

    /// <summary>The C# record of an item of that <c>record</c>, with its namespace; known to the units only.</summary>
    public string? ItemRecord { get; init; }

    /// <summary>Whether it has no table and no type: its members are in what extends it.</summary>
    public bool IsTemplate => Kind != EntityKind.Concrete;

    /// <summary>Whether a row always has a value of the member, which is then never assigned <c>null</c> (052).</summary>
    public bool Requires(string member) =>
        Properties.FirstOrDefault(x => x.Name == member) is { } property
            ? !property.IsNullable
            : References.Any(x => x.Name == member && x.IsRequired);

    /// <summary>
    /// Where the collection that the member is is stored: the one question about the three kinds of collection (048).
    /// Null for a member that is no collection, and for no member at all.
    /// </summary>
    public CollectionStorage? PlaceOf(string member) =>
        Properties.FirstOrDefault(x => x.Name == member)?.Place
        ?? References.FirstOrDefault(x => x.Name == member)?.Place
        ?? (Collections.Any(x => x.Name == member) ? CollectionStorage.Table : null);
}

/// <summary>What an entity that is a view is read from (099).</summary>
/// <param name="Query">
/// Its query; null where it could not be read, which has been said, and for an external one, which declares its members.
/// </param>
internal sealed record ViewModel(QueryModel? Query)
{
    /// <summary>The entities that it reads, directly and through other views, as <c>module.Entity</c>, in order.</summary>
    public EquatableArray<string> Reads { get; init; } = new([]);

    /// <summary>Whether it keeps its rows, as <c>@materialized</c> says.</summary>
    public bool IsMaterialized { get; init; }
}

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
    /// <summary>Whether no file declares it: a column that the table of a collection has for itself (048).</summary>
    public bool IsOfTheTable { get; init; }

    /// <summary>Where a file declares it by its name, or null.</summary>
    public LocationInfo? DeclaredAt => IsOfTheTable ? null : NameLocation;

    /// <summary>The trait that declares it, or null (035).</summary>
    public string? Trait { get; init; }

    /// <summary>The alias that the type is written with, or null (035).</summary>
    public string? Alias { get; init; }

    /// <summary>The C# type of the user that the scalar of the member gives it (045), or null.</summary>
    public CSharpType? CSharp { get; init; }

    /// <summary>The scalar that the member is declared with, with a C# type or without, or null (092).</summary>
    public string? Scalar { get; init; }

    /// <summary>The type as a message names it.</summary>
    public string TypeName => Alias ?? CSharp?.Scalar ?? DslType;

    /// <summary>
    /// Where the collection that the member is is stored, which whoever declares the member says; null for a member of
    /// one value.
    /// </summary>
    public CollectionStorage? Place { get; init; }

    /// <summary>Whether the member is a collection of values, which is one column (037).</summary>
    public bool IsValueCollection => Place == CollectionStorage.Column;

    /// <summary>Whether the database fills the column at the insert (<c>@generated</c>).</summary>
    public bool IsGenerated { get; init; }

    /// <summary>
    /// What the database computes and keeps in the column (116), over the members of the entity; null for a column that
    /// is written. Nobody writes one that has it.
    /// </summary>
    public IndexComputation? Kept { get; init; }

    /// <summary>The value of <c>@default</c>, or null without one.</summary>
    public MemberDefault? Default { get; init; }

    /// <summary>
    /// The PostgreSQL type of the column, or null for that of the value type (044): what <c>@column_type</c> says, or else
    /// what the size says (079).
    /// </summary>
    public DatabaseColumnType? ColumnType { get; init; }

    /// <summary>The size that the type says, which SQLite checks (079), or null.</summary>
    public TypeSize? Size { get; init; }

    public StoredType Stored => StoredType.Of(DslType, ColumnType);

    /// <summary>
    /// Whether it is no member of its own but a to-one reference, as what a constraint names: the column of the key that the
    /// reference holds.
    /// </summary>
    public bool StandsForReference { get; init; }

    /// <summary>What it is of a reference, when a constraint names one part of the reference alone (096); else null.</summary>
    public HeldReferencePart? HeldPart { get; init; }

    /// <summary>Whether something fills it that an assignment would write in place of.</summary>
    public bool IsFilledByOthers => Fill is MemberFill.Database or MemberFill.Version;

    /// <summary>Who writes the member when a command does not.</summary>
    public MemberFill Fill =>
        IsGenerated || Kept is not null ? MemberFill.Database
        : IsConcurrency ? MemberFill.Version
        : Default is not null || IsValueCollection ? MemberFill.Default
        : MemberFill.None;

    /// <summary>The member as one of the base of its scalar, which is what is read of it with no C# type of the user.</summary>
    public PropertyModel OfItsBase() =>
        CSharp is { } type ? this with { ClrType = type.DatabaseTypeName, CSharp = null } : this;
}

/// <summary>How an entity holds one part of the key that a reference of it refers to (040, 096).</summary>
/// <param name="IsShared">Whether a member of the entity has the column.</param>
/// <param name="Guards">
/// The columns that say whether an optional reference is there, where the column of the part does not: that of a shared
/// one may have a value without the reference.
/// </param>
internal sealed record HeldReferencePart(bool IsShared, EquatableArray<string> Guards);

/// <summary>The value of a <c>@default</c>, or of the <c>=</c> of a migration (031), as written.</summary>
/// <param name="Text">The content of a text, or the number or word.</param>
/// <param name="IsString">Whether it was written in quotes.</param>
/// <param name="IsNow">Whether it is <c>now()</c>, the clock of the language.</param>
/// <param name="Location">Where the annotation stands, or the value of the <c>=</c>.</param>
internal sealed record MemberDefault(string Text, bool IsString, bool IsNow, LocationInfo Location)
{
    /// <summary>The clock of the language, as it is written.</summary>
    public const string Clock = "now()";

    /// <summary>The session value of <c>@default(session.name)</c> (041), or null.</summary>
    public SessionName? Session { get; init; }

    /// <summary>
    /// Whether the module declares a function <c>now</c> of its own, so that the clock is written <c>std.now()</c> (105).
    /// </summary>
    public bool IsClockHidden { get; init; }

    /// <summary>
    /// The call of a function of the database that <c>@default(name(…))</c> writes (066), with literals as arguments, or
    /// null. <see cref="Text"/> is then the call as GoodbQL writes it.
    /// </summary>
    public FunctionExpression? Call { get; init; }

    /// <summary>The name of the function that <see cref="Call"/> calls, or null.</summary>
    public string? Function => Call?.Name;

    /// <summary>The module of the function of <see cref="Call"/>, in an entity of <paramref name="module"/> (072).</summary>
    public string FunctionModule(string module) => Call?.Library ?? module;

    /// <summary>This default with another name for the session value that it reads (123).</summary>
    public MemberDefault Reading(SessionName session) =>
        this with
        {
            Session = session,
            Text = session.Written,
        };

    /// <summary>This value as an entity of <paramref name="module"/> writes it: its own module is not named.</summary>
    public MemberDefault SeenFrom(string module) =>
        Call is { UsesColons: false } call && call.Library == module ? Naming(null) : this;

    /// <summary>This call with the module of its function written before it, or with none; any other value as it is.</summary>
    public MemberDefault Naming(string? module)
    {
        if (Call is not { } call)
        {
            return this;
        }

        var prefix = module is null ? string.Empty : module + ".";

        return this with
        {
            Call = call with { Library = module },
            Text = prefix + call.Name + Text.Substring(Text.IndexOf('(')),
        };
    }
}

/// <summary>One <c>@policy(condition)</c> (041).</summary>
/// <param name="Condition">What it holds a row to.</param>
/// <param name="SqlName">The name that <c>name:</c> pins, or null.</param>
/// <param name="Database">The database of <c>@postgres::policy</c>; null for one that every database has to hold.</param>
/// <param name="Location">Where it stands.</param>
internal sealed record PolicyModel(
    Expression Condition,
    string? SqlName,
    DatabaseName? Database,
    LocationInfo Location
)
{
    /// <summary>The trait that declares it, or null.</summary>
    public string? Trait { get; init; }

    /// <summary>Whether every database has to hold it.</summary>
    public bool HoldsEverywhere => Database is null;

    /// <summary>The roles of <c>to:</c>, sorted; none for a policy for every role (065).</summary>
    public EquatableArray<RoleName> Roles { get; init; } = new([]);

    /// <summary>Whether it is for some roles alone, and adds rows to what the others give them.</summary>
    public bool IsOfRoles { get; init; }

    /// <summary>The one command of <c>for:</c>; null for a policy of every command (069).</summary>
    public PolicyCommand? Command { get; init; }

    /// <summary>Whether <c>force: true</c> holds the owner of the table to the policy too (082).</summary>
    public bool IsForced { get; init; }

    /// <summary>Whether two policies declare the same database, name, roles, command, condition and <c>force:</c>.</summary>
    public bool IsSameAs(PolicyModel other) =>
        IsSameWithoutForce(other) && IsForced == other.IsForced;

    /// <summary>Whether two policies agree on everything except <c>force:</c> (082).</summary>
    public bool IsSameWithoutForce(PolicyModel other) =>
        Database == other.Database
        && SqlName == other.SqlName
        && Roles == other.Roles
        && Command == other.Command
        && Condition.IsSameAs(other.Condition);
}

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
    /// <summary>Whether no file declares it: that of an item to the owner of its collection (048).</summary>
    public bool IsOfTheTable { get; init; }

    /// <summary>Where a file declares it by its name, or null.</summary>
    public LocationInfo? DeclaredAt => IsOfTheTable ? null : NameLocation;

    /// <summary>Whether what it leads to are rows; the values that an entity holds (047) are none.</summary>
    public bool LeadsToRows => Storage is not EntityMemberStorage;

    /// <summary>
    /// The module of the target (049): written in front of it, or found by its name; null before the files are linked
    /// and where the entities of one module stand alone.
    /// </summary>
    public string? TargetModule { get; init; }

    /// <summary>Whether several declarations may be meant, which has been said of it (ORM043).</summary>
    public bool IsAmbiguous { get; init; }

    /// <summary>
    /// The target as a migration of <paramref name="module"/> writes it: with its module when that is another one.
    /// </summary>
    public string TargetWrittenIn(string? module) =>
        TargetModule is { Length: > 0 } target && module is not null && target != module
            ? $"{target}.{TargetEntity}"
            : TargetEntity;

    /// <summary>Whether the reference means <paramref name="entity"/>.</summary>
    public bool Means(EntityModel entity)
    {
        // One that is not linked may be written with its module, as in a migration.
        var written = TargetModule is null
            ? QualifiedTypeName.Parse(TargetEntity)
            : QualifiedTypeName.Of(TargetModule, TargetEntity);

        return entity.Name == written.Name
            && (written.Module is null || entity.Module is null || written.Module == entity.Module);
    }

    /// <summary>The trait that declares it, or null (035).</summary>
    public string? Trait { get; init; }

    /// <summary>The alias that the target or the whole type is written with, or null (035).</summary>
    public string? Alias { get; init; }

    /// <summary>The target as a message names it.</summary>
    public string TypeName => Alias ?? TargetEntity;

    /// <summary>The target as the message that finds none names it: an alias with what it stands for.</summary>
    public string TargetAsWritten => Alias is null ? TargetEntity : $"{Alias} = {TargetEntity}";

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

    /// <summary>
    /// The parts of the target key named in <c>by (…)</c>, each optionally shared with a member of the owner (086);
    /// empty when referring to the target's primary key with own columns alone.
    /// </summary>
    public EquatableArray<ReferenceByPart> KeyParts { get; init; }

    /// <summary>Whether an explicit <c>by (…)</c> key clause was written (086).</summary>
    public bool HasExplicitKey => KeyParts.Count > 0;

    /// <summary>Where <c>by</c> was written, or null when no <c>by (…)</c> clause is present (086).</summary>
    public LocationInfo? ByLocation { get; init; }

    /// <summary>The parts of <see cref="KeyParts"/> that are held by members of the owner (040, 086).</summary>
    public IEnumerable<ReferenceByPart> SharedParts => KeyParts.Where(x => x.IsShared);

    /// <summary>Whether at least one part of the key is shared with a member of the owner.</summary>
    public bool HasSharedParts => KeyParts.Any(x => x.IsShared);

    /// <summary>Whether every part of an explicit <c>by (…)</c> key is shared with a member of the owner (086).</summary>
    public bool IsAllShared => KeyParts.Count > 0 && KeyParts.All(x => x.IsMeantShared);

    /// <summary>
    /// Parenthesized <c>(name: value)</c> pairs whose names are all collection options, kept for
    /// <c>SchemaValidator</c> to distinguish a misplaced collection option (<c>ORM300</c>) from removed shared-part
    /// syntax (<c>ORM105</c>) once the target entity is known.
    /// </summary>
    public EquatableArray<SharedPart> AmbiguousCollectionOptions { get; init; }

    /// <summary>Whether removed <c>Target(a: b)</c> syntax was already reported as <c>ORM105</c>.</summary>
    public bool HasRemovedSharedForm { get; init; }

    /// <summary>
    /// Whether the rules of the schema refuse it, so that a unit finds no column of it; known once the file is held to
    /// them.
    /// </summary>
    public bool IsRefused { get; init; }

    /// <summary>
    /// Where the values of a collection of values are kept when that is not a column, in which case
    /// <see cref="TargetEntity"/> is the entity that holds them (047); null for every collection of entities.
    /// </summary>
    public ValueStorage? Storage { get; init; }

    /// <summary>
    /// The table of a collection with a table of its own, as the units see it: an entity that no file declares (048).
    /// </summary>
    public EntityModel? CollectionTable { get; init; }

    /// <summary>Which place keeps the collection; null for a reference to one entity.</summary>
    public CollectionStorage? Place =>
        Kind == ReferenceKind.Ref ? null
        : CollectionTable is null ? CollectionStorage.Entity
        : CollectionStorage.Table;

    /// <summary>What the database does when the row referred to is deleted (084, 086).</summary>
    public ForeignKeyDeleteRule DeleteRule { get; init; }

    /// <summary>Where <c>@when_deleted(…)</c> is written, or null when using the default rule (084).</summary>
    public LocationInfo? DeleteRuleLocation { get; init; }

    /// <summary>When the database checks the foreign key (097).</summary>
    public ForeignKeyCheckTime CheckTime { get; init; }

    /// <summary>Where <c>@checked_at(…)</c> is written, or null for the default time (097).</summary>
    public LocationInfo? CheckTimeLocation { get; init; }

    /// <summary>The name that <c>@foreign_key(name: "…")</c> gives its foreign key; null for the derived one.</summary>
    public WrittenForeignKeyName? ForeignKeyName { get; init; }
}

/// <summary>The name of a foreign key as a reference gives it.</summary>
/// <param name="Name">The name, used as it is written.</param>
/// <param name="Location">Where <c>@foreign_key</c> stands.</param>
internal sealed record WrittenForeignKeyName(DatabaseIdentifier Name, LocationInfo Location);

/// <summary>One part of the target key named in <c>by (…)</c> on a reference (086).</summary>
/// <param name="Part">The member (or <c>ref.part</c>) of the target.</param>
/// <param name="SharedWith">
/// The member of the owner that holds this part (<c>a shared</c> sets <c>SharedWith = a</c>;
/// <c>a shared with x</c> sets <c>SharedWith = x</c>); <see langword="null"/> when held in a column of the reference.
/// </param>
/// <param name="Location">Where the part is written.</param>
/// <param name="SharedLocation">Where <c>shared</c> (or the owner member after <c>with</c>) is written, or null.</param>
internal sealed record ReferenceByPart(
    string Part,
    string? SharedWith,
    LocationInfo Location,
    LocationInfo? SharedLocation = null
)
{
    public bool IsShared => SharedWith is not null;

    /// <summary>
    /// Where the parser refused how the part is shared, which the rules of the schema may say better (#144); null
    /// otherwise.
    /// </summary>
    public LocationInfo? RefusedAt { get; init; }

    /// <summary>Whether the part is shared, or was written to be and refused.</summary>
    public bool IsMeantShared => IsShared || RefusedAt is not null;

    /// <summary>Canonical written form of this part inside <c>by (…)</c>.</summary>
    public string Written =>
        !IsShared ? Part
        : SharedWith == Part ? $"{Part} shared"
        : $"{Part} shared with {SharedWith}";
}

/// <summary>A removed <c>(part: member)</c> pair kept only for disambiguating <c>ORM300</c> vs <c>ORM105</c>.</summary>
/// <param name="Part">The name before <c>:</c>.</param>
/// <param name="Member">The name after <c>:</c>.</param>
/// <param name="Location">Where the pair is written.</param>
internal sealed record SharedPart(string Part, string Member, LocationInfo Location);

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
