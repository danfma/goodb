using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Schema.Policies;

namespace Goodb.SourceGeneration.Parsing.Migrations;

/// <summary>The syntax tree of one migration (031). What it means is for the replay to say.</summary>
/// <param name="Path">The file.</param>
/// <param name="WithoutTransaction">Whether it starts with <c>without transaction;</c>.</param>
/// <param name="Statements">
/// In the order written. One that could not be read is not among them, and one that was read may lack a member: only the
/// statements of a file that <see cref="IsValid"/> are all of it.
/// </param>
/// <param name="Diagnostics">What is wrong with the file.</param>
internal sealed record MigrationFile(
    string Path,
    bool WithoutTransaction,
    EquatableArray<ChangeStatement> Statements,
    EquatableArray<DiagnosticInfo> Diagnostics
)
{
    /// <summary>Whether nothing is wrong with the file, so that it can be replayed.</summary>
    public bool IsValid => Diagnostics.Count == 0;

    /// <summary>The file with what a project of these databases is told of it (095).</summary>
    public MigrationFile For(TargetDatabase database) =>
        Diagnostics.All(x => x.IsToldFor(database))
            ? this
            : this with
            {
                Diagnostics = new EquatableArray<DiagnosticInfo>([
                    .. Diagnostics.Where(x => x.IsToldFor(database)),
                ]),
            };
}

/// <summary>The databases a <c>sql</c> block is for.</summary>
[System.Flags]
internal enum SqlDialects
{
    PostgreSql = 1,
    Sqlite = 2,
}

/// <summary>A name of a module or an entity, with the module written in front of it, if any.</summary>
internal sealed record DeclarationName(string? Module, string Name, LocationInfo Location);

/// <summary>The name of a member.</summary>
internal sealed record MemberName(string Name, LocationInfo Location);

/// <summary>One statement of a migration.</summary>
/// <param name="Location">Its first word.</param>
internal abstract record ChangeStatement(LocationInfo Location);

/// <summary>A statement that changes the replayed schema: what <c>declare</c> holds.</summary>
/// <param name="Location">Its first word.</param>
internal abstract record StructuralStatement(LocationInfo Location) : ChangeStatement(Location);

/// <summary>A statement that runs as it is and changes no schema: what <c>run</c> holds.</summary>
/// <param name="Location">Its first word.</param>
internal abstract record RunStatement(LocationInfo Location) : ChangeStatement(Location);

/// <summary><c>module x;</c>, the module of the names that follow.</summary>
internal sealed record ModuleScope(DeclarationName Module, LocationInfo Location)
    : ChangeStatement(Location);

internal sealed record CreateModule(DeclarationName Module, string? Schema, LocationInfo Location)
    : StructuralStatement(Location);

/// <summary>What a statement that declares a whole entity says of its table (049).</summary>
internal enum EntityOrigin
{
    /// <summary><c>create entity</c>: the table is made.</summary>
    Created,

    /// <summary><c>external entity</c>: the table is of another project, declared or declared anew.</summary>
    External,

    /// <summary><c>adopt entity</c>: the table of an external entity is managed from here on, as it is.</summary>
    Adopted,
}

/// <summary>
/// <c>create entity</c>, <c>external entity</c>, <c>external view</c> or <c>adopt entity</c>, with what stands over it and
/// its members.
/// </summary>
internal sealed record CreateEntity(
    DeclarationName Entity,
    string? Table,
    string? Schema,
    EquatableArray<ConstraintModel> Constraints,
    EquatableArray<MigrationMember> Members,
    LocationInfo Location,
    EntityOrigin Origin = EntityOrigin.Created
) : StructuralStatement(Location)
{
    /// <summary>Whether it is <c>external view</c> (099), whose members are columns and which has no rule.</summary>
    public bool IsView { get; init; }

    /// <summary>The indexes that stand over it (063); those of a member are in the member.</summary>
    public EquatableArray<IndexModel> Indexes { get; init; } = new([]);

    /// <summary>The policies that stand over it (041).</summary>
    public EquatableArray<PolicyModel> Policies { get; init; } = new([]);
}

/// <summary><c>create session</c> (041), in the module of the scope.</summary>
internal sealed record CreateSession(SessionDeclaration Session, LocationInfo Location)
    : StructuralStatement(Location);

/// <summary><c>alter session</c>, which restates the value whole.</summary>
internal sealed record AlterSession(SessionDeclaration Session, LocationInfo Location)
    : StructuralStatement(Location);

/// <summary><c>drop session name;</c></summary>
internal sealed record DropSession(string Name, LocationInfo Location)
    : StructuralStatement(Location);

/// <summary><c>create function</c> (066), in the module of the scope.</summary>
internal sealed record CreateFunction(DatabaseFunction Function, LocationInfo Location)
    : StructuralStatement(Location);

/// <summary><c>alter function</c>, which restates the declaration whole.</summary>
internal sealed record AlterFunction(DatabaseFunction Function, LocationInfo Location)
    : StructuralStatement(Location);

/// <summary><c>drop function name;</c></summary>
internal sealed record DropFunction(string Name, LocationInfo Location)
    : StructuralStatement(Location);

/// <summary>
/// <c>create view</c>, <c>alter view</c> or <c>adopt view</c> (099), each of which declares the view whole.
/// </summary>
/// <param name="View">The view.</param>
/// <param name="Table">What <c>@table</c> calls it in the database, or none.</param>
/// <param name="Schema">The <c>schema:</c> of that <c>@table</c>.</param>
/// <param name="Query">What it is read from.</param>
/// <param name="IsNew">Whether there is no view of the name yet.</param>
/// <param name="Location">Its first word.</param>
internal sealed record DeclareView(
    DeclarationName View,
    string? Table,
    string? Schema,
    QueryModel Query,
    bool IsNew,
    LocationInfo Location
) : StructuralStatement(Location)
{
    /// <summary>Whether <see cref="Query"/> is another one where the module has a <c>function distinct</c>.</summary>
    public bool MayCallDistinct { get; init; }

    /// <summary>That other one; null when it cannot be read so.</summary>
    public QueryModel? QueryCallingDistinct { get; init; }

    /// <summary>
    /// The query as the build reads it, which knows whether the module declares a <c>function distinct</c>; null when it
    /// cannot be read with it.
    /// </summary>
    public QueryModel? QueryWhere(bool moduleHasDistinct) =>
        moduleHasDistinct && MayCallDistinct ? QueryCallingDistinct : Query;

    /// <summary>Whether it is <c>adopt view</c>: an external view is of the project from here on, as it is.</summary>
    public bool IsAdopted { get; init; }

    /// <summary>Whether <c>@materialized</c> says that it keeps its rows.</summary>
    public bool IsMaterialized { get; init; }

    /// <summary>What the <c>rules</c> of a materialized one declare.</summary>
    public EquatableArray<IndexModel> Indexes { get; init; } = new([]);
}

/// <summary><c>drop view name;</c>, which only forgets an external one.</summary>
internal sealed record DropView(DeclarationName View, LocationInfo Location)
    : StructuralStatement(Location);

/// <summary><c>alter module</c>.</summary>
/// <param name="Module">The module.</param>
/// <param name="Schema">From <c>@schema</c> in front of <c>module</c>.</param>
/// <param name="RemovesSchema">Whether it says <c>remove @schema;</c>.</param>
/// <param name="Location">Its first word.</param>
internal sealed record AlterModule(
    DeclarationName Module,
    string? Schema,
    bool RemovesSchema,
    LocationInfo Location
) : StructuralStatement(Location);

/// <summary><c>alter entity</c>.</summary>
/// <param name="Entity">The entity.</param>
/// <param name="Table">The table of the <c>@table</c> in front of <c>entity</c>.</param>
/// <param name="Schema">The <c>schema:</c> of that <c>@table</c>.</param>
/// <param name="Changes">What the block says, or nothing.</param>
/// <param name="Location">Its first word.</param>
internal sealed record AlterEntity(
    DeclarationName Entity,
    string? Table,
    string? Schema,
    EquatableArray<MemberChange> Changes,
    LocationInfo Location
) : StructuralStatement(Location);

internal sealed record RenameModule(DeclarationName From, DeclarationName To, LocationInfo Location)
    : StructuralStatement(Location);

internal sealed record RenameEntity(DeclarationName From, DeclarationName To, LocationInfo Location)
    : StructuralStatement(Location);

/// <summary><c>keep module x;</c> or <c>keep entity x;</c>.</summary>
internal sealed record KeepDeclaration(
    DeclarationKind Kind,
    DeclarationName Name,
    LocationInfo Location
) : StructuralStatement(Location);

internal sealed record RestoreDeclaration(
    DeclarationKind Kind,
    DeclarationName Name,
    LocationInfo Location
) : StructuralStatement(Location);

internal sealed record DropDeclaration(
    DeclarationKind Kind,
    DeclarationName Name,
    LocationInfo Location
) : StructuralStatement(Location);

/// <summary><c>declare { … } run { … }</c>.</summary>
/// <param name="Changes">What changes in the replayed schema.</param>
/// <param name="Run">What runs instead: <see cref="SqlBlock"/>s and <see cref="Todo"/>s.</param>
/// <param name="Location">Its first word.</param>
internal sealed record Declare(
    EquatableArray<StructuralStatement> Changes,
    EquatableArray<RunStatement> Run,
    LocationInfo Location
) : ChangeStatement(Location);

/// <summary><c>sql { … }</c>, or <c>database::sql { … }</c>.</summary>
/// <param name="Dialects">Those named, or both.</param>
/// <param name="Body">What stands between the braces, as written.</param>
/// <param name="BodyLocation">Where that stands.</param>
/// <param name="Location">The word <c>sql</c>.</param>
internal sealed record SqlBlock(
    SqlDialects Dialects,
    string Body,
    LocationInfo BodyLocation,
    LocationInfo Location
) : RunStatement(Location);

/// <summary><c>todo;</c>.</summary>
internal sealed record Todo(LocationInfo Location) : RunStatement(Location);

/// <summary>
/// An <c>insert</c>, <c>update</c> or <c>delete</c>, as a mutation writes it: it changes rows and no part of the schema.
/// </summary>
internal sealed record DataStatement(CommandModel Command, LocationInfo Location)
    : ChangeStatement(Location);

/// <summary>One change inside <c>alter entity</c>.</summary>
/// <param name="Location">Its first word.</param>
internal abstract record MemberChange(LocationInfo Location);

internal sealed record AddMember(MigrationMember Member, LocationInfo Location)
    : MemberChange(Location);

internal sealed record AlterMember(MigrationMember Member, LocationInfo Location)
    : MemberChange(Location);

internal sealed record RestoreMember(MigrationMember Member, LocationInfo Location)
    : MemberChange(Location);

internal sealed record RenameMember(MemberName From, MemberName To, LocationInfo Location)
    : MemberChange(Location);

internal sealed record KeepMember(MemberName Member, LocationInfo Location)
    : MemberChange(Location);

internal sealed record DropMember(MemberName Member, LocationInfo Location)
    : MemberChange(Location);

/// <summary><c>add @primary(…);</c>, <c>add @unique(…);</c> or <c>add @check(…);</c>.</summary>
internal sealed record AddEntityAnnotation(ConstraintModel Constraint, LocationInfo Location)
    : MemberChange(Location);

/// <summary>
/// <c>add @index(…);</c>, <c>add @postgres::index(…);</c>, <c>add @unique(…, where: …);</c> (063) or
/// <c>add postgres::no_overlap(…);</c> (108), or the same after
/// <c>adopt</c>. For the replay both bring the index.
/// </summary>
internal sealed record AddIndex(IndexModel Index, LocationInfo Location) : MemberChange(Location)
{
    /// <summary><c>adopt</c>: the database has the index already, and nothing makes it.</summary>
    public bool IsAdopted { get; init; }
}

/// <summary><c>remove @index(name: "…");</c> (063), which names the index in the database.</summary>
internal sealed record RemoveIndex(string Name, LocationInfo Location) : MemberChange(Location)
{
    /// <summary><c>remove postgres::no_overlap(name: "…");</c> (108): neither removes what the other says.</summary>
    public bool IsNoOverlap { get; init; }
}

/// <summary><c>add @policy(…);</c> or <c>add @postgres::policy(…);</c> (041).</summary>
internal sealed record AddPolicy(PolicyModel Policy, LocationInfo Location)
    : MemberChange(Location);

/// <summary><c>remove @policy(…);</c>, which names the policy by what it says.</summary>
internal sealed record RemovePolicy(PolicyModel Policy, LocationInfo Location)
    : MemberChange(Location);

/// <summary><c>remove @primary(…);</c></summary>
internal sealed record RemovePrimary(EquatableArray<MemberName> Members, LocationInfo Location)
    : MemberChange(Location);

/// <summary><c>remove @unique(…);</c>, with the <c>name:</c> it was given, if any.</summary>
internal sealed record RemoveUnique(
    EquatableArray<MemberName> Members,
    string? Name,
    LocationInfo Location
) : MemberChange(Location);

/// <summary><c>remove @check(name: "…");</c>, or that of one database (061).</summary>
/// <param name="Name">The name of the constraint.</param>
/// <param name="Database">The one database whose check goes, or <see langword="null"/> for every check of the name.</param>
/// <param name="Location">Where it is written.</param>
internal sealed record RemoveCheck(string Name, DatabaseName? Database, LocationInfo Location)
    : MemberChange(Location);

/// <summary><c>remove @table;</c></summary>
internal sealed record RemoveTable(LocationInfo Location) : MemberChange(Location);

/// <summary><c>remove constraint "…";</c>, by its name in the database.</summary>
internal sealed record RemoveConstraintByName(string Name, LocationInfo Location)
    : MemberChange(Location);

/// <summary>A member as a migration writes it: what the schema parser makes of it, and the value of <c>=</c>.</summary>
/// <param name="Parsed">The member.</param>
/// <param name="Fill">What existing rows get, or <see langword="null"/> when nothing is said of them.</param>
internal sealed record MigrationMember(ParsedMember Parsed, ExistingRowsFill? Fill)
{
    public string Name => Parsed.Name;
}

/// <summary>The <c>= value</c> of a member.</summary>
/// <param name="Location">Where the value stands.</param>
internal abstract record ExistingRowsFill(LocationInfo Location);

/// <summary><c>= todo</c>: a person has to decide.</summary>
internal sealed record UndecidedFill(LocationInfo Location) : ExistingRowsFill(Location);

/// <summary>A literal or <c>now()</c>, read as the value of a <c>@default</c> is.</summary>
internal sealed record GivenFill(MemberDefault Value) : ExistingRowsFill(Value.Location);

/// <summary>A statement about an extension of PostgreSQL (043), which is of the database and of no module.</summary>
/// <param name="Extension">The name of the extension; it has no module.</param>
/// <param name="Location">Its first word.</param>
internal abstract record ExtensionStatement(DeclarationName Extension, LocationInfo Location)
    : StructuralStatement(Location);

/// <summary><c>create postgres::extension x @schema("s");</c></summary>
internal sealed record CreateExtension(
    DeclarationName Extension,
    string Schema,
    LocationInfo Location
) : ExtensionStatement(Extension, Location);

/// <summary><c>alter postgres::extension x @schema("s");</c></summary>
internal sealed record AlterExtension(
    DeclarationName Extension,
    string Schema,
    LocationInfo Location
) : ExtensionStatement(Extension, Location);

internal sealed record KeepExtension(DeclarationName Extension, LocationInfo Location)
    : ExtensionStatement(Extension, Location);

internal sealed record RestoreExtension(DeclarationName Extension, LocationInfo Location)
    : ExtensionStatement(Extension, Location);

internal sealed record DropExtension(DeclarationName Extension, LocationInfo Location)
    : ExtensionStatement(Extension, Location);
