using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing.Annotations;

namespace Goodb.SourceGeneration.Parsing.Migrations;

/// <summary>The syntax tree of one migration (031). What it means is for the replay to say.</summary>
/// <param name="Path">The file.</param>
/// <param name="WithoutTransaction">Whether it starts with <c>without transaction;</c>.</param>
/// <param name="Statements">In the order written. One that could not be read is not among them.</param>
/// <param name="Diagnostics">What is wrong with the file.</param>
internal sealed record MigrationFile(
    string Path,
    bool WithoutTransaction,
    EquatableArray<ChangeStatement> Statements,
    EquatableArray<DiagnosticInfo> Diagnostics
);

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

/// <summary><c>module x;</c>, the module of the names that follow.</summary>
internal sealed record ModuleScope(DeclarationName Module, LocationInfo Location)
    : ChangeStatement(Location);

internal sealed record CreateModule(DeclarationName Module, string? Schema, LocationInfo Location)
    : ChangeStatement(Location);

/// <summary><c>create entity</c>, with what stands over it and its members.</summary>
internal sealed record CreateEntity(
    DeclarationName Entity,
    string? Table,
    string? Schema,
    EquatableArray<ConstraintModel> Constraints,
    EquatableArray<MigrationMember> Members,
    LocationInfo Location
) : ChangeStatement(Location);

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
) : ChangeStatement(Location);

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
) : ChangeStatement(Location);

internal sealed record RenameModule(DeclarationName From, DeclarationName To, LocationInfo Location)
    : ChangeStatement(Location);

internal sealed record RenameEntity(DeclarationName From, DeclarationName To, LocationInfo Location)
    : ChangeStatement(Location);

/// <summary><c>keep module x;</c> or <c>keep entity x;</c>.</summary>
internal sealed record KeepDeclaration(
    DeclarationKind Kind,
    DeclarationName Name,
    LocationInfo Location
) : ChangeStatement(Location);

internal sealed record RestoreDeclaration(
    DeclarationKind Kind,
    DeclarationName Name,
    LocationInfo Location
) : ChangeStatement(Location);

internal sealed record DropDeclaration(
    DeclarationKind Kind,
    DeclarationName Name,
    LocationInfo Location
) : ChangeStatement(Location);

/// <summary><c>declare { … } run { … }</c>.</summary>
/// <param name="Changes">What changes in the replayed schema.</param>
/// <param name="Run">What runs instead: <see cref="SqlBlock"/>s and <see cref="Todo"/>s.</param>
/// <param name="Location">Its first word.</param>
internal sealed record Declare(
    EquatableArray<ChangeStatement> Changes,
    EquatableArray<ChangeStatement> Run,
    LocationInfo Location
) : ChangeStatement(Location);

/// <summary><c>sql { … }</c>.</summary>
/// <param name="Dialects">Those named, or both.</param>
/// <param name="Body">What stands between the braces, as written.</param>
/// <param name="BodyLocation">Where that stands.</param>
/// <param name="Location">The word <c>sql</c>.</param>
internal sealed record SqlBlock(
    SqlDialects Dialects,
    string Body,
    LocationInfo BodyLocation,
    LocationInfo Location
) : ChangeStatement(Location);

/// <summary><c>todo;</c>.</summary>
internal sealed record Todo(LocationInfo Location) : ChangeStatement(Location);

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

/// <summary>What <c>remove</c> takes away.</summary>
internal enum RemovedAnnotation
{
    Primary,
    Unique,
    Check,
    Table,
}

/// <summary><c>remove @unique(…);</c> and its like.</summary>
/// <param name="Annotation">Which.</param>
/// <param name="Members">Those of <c>@primary</c> and <c>@unique</c>.</param>
/// <param name="Name">The <c>name:</c> of <c>@unique</c> and <c>@check</c>.</param>
/// <param name="Location">Its first word.</param>
internal sealed record RemoveEntityAnnotation(
    RemovedAnnotation Annotation,
    EquatableArray<MemberName> Members,
    string? Name,
    LocationInfo Location
) : MemberChange(Location);

/// <summary><c>remove constraint "…";</c>, by its name in the database.</summary>
internal sealed record RemoveConstraintByName(string Name, LocationInfo Location)
    : MemberChange(Location);

/// <summary>A member as a migration writes it: what the schema parser makes of it, and the value of <c>=</c>.</summary>
/// <param name="Property">A value member, with its constraints, or <see langword="null"/>.</param>
/// <param name="Reference">A reference, or <see langword="null"/>.</param>
/// <param name="Fill">What existing rows get.</param>
internal sealed record MigrationMember(
    PropertyModel? Property,
    ReferenceModel? Reference,
    ExistingRowsFill? Fill
)
{
    public string Name => Property?.Name ?? Reference!.Name;

    /// <summary>Those of the member; a reference has none.</summary>
    public EquatableArray<ConstraintModel> Constraints => Property?.Constraints ?? default;
}

/// <summary>What the value after <c>=</c> is.</summary>
internal enum ExistingRowsFillKind
{
    Text,
    Number,
    Boolean,
    Now,
    Todo,
}

/// <summary>The <c>= value</c> of a member.</summary>
/// <param name="Kind">What it is.</param>
/// <param name="Value">The content of a text, or the number or word as written.</param>
/// <param name="Location">Where it starts.</param>
internal sealed record ExistingRowsFill(
    ExistingRowsFillKind Kind,
    string Value,
    LocationInfo Location
);
