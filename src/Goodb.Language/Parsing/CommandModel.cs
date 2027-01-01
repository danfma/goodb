using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>Parsed + validated commands for one GoodbQL file (<c>.goql</c>). Equatable for caching.</summary>
/// <param name="ModuleName">The declared module (shared with the schema; drives the namespace).</param>
/// <param name="FilePath">The query/command file path (used to derive the generated namespace, FR-046).</param>
/// <param name="Commands">The declared commands, in source order.</param>
/// <param name="Diagnostics">Syntax diagnostics collected while building the model.</param>
internal sealed record CommandFile(
    string ModuleName,
    string FilePath,
    EquatableArray<CommandModel> Commands,
    EquatableArray<DiagnosticInfo> Diagnostics
)
{
    /// <summary>Whether the file is free of error-severity diagnostics and safe to emit.</summary>
    /// <remarks>A removed form (105) leaves its unit out and no other, and the unit may have more of them.</remarks>
    public bool IsValid =>
        Diagnostics.All(x => x.Descriptor == DiagnosticDescriptors.RemovedDeclarationSyntax);

    /// <summary>
    /// The mutations of a file as it was parsed. What is wrong with its text is said once, by its queries'
    /// <see cref="QueryFile"/>.
    /// </summary>
    public static CommandFile Of(string filePath, UnitParseResult parse) =>
        new(
            parse.ModuleName,
            filePath,
            new EquatableArray<CommandModel>([.. parse.Commands]),
            new EquatableArray<DiagnosticInfo>([])
        );
}

/// <summary>The kind of write command (FR-002).</summary>
internal enum CommandKind
{
    /// <summary><c>insert</c></summary>
    Insert,

    /// <summary><c>update</c></summary>
    Update,

    /// <summary><c>delete</c></summary>
    Delete,

    /// <summary><c>refresh</c> of a materialized view (099), which writes no row that anybody counts.</summary>
    Refresh,

    /// <summary>The call of a function of the database that gives nothing (110).</summary>
    Call,
}

/// <summary>A single authored write command (003: <c>insert|update|delete Entity alias …</c>).</summary>
/// <param name="Name">The unit's authored snake_case name (becomes a PascalCase method via <see cref="Emit.Naming.ToPascalCase"/>).</param>
/// <param name="Kind">The command kind.</param>
/// <param name="RootEntity">The target entity.</param>
/// <param name="Alias">The subject alias declared after the entity (003 — member refs are alias-qualified).</param>
/// <param name="Parameters">Declared parameters, in source order.</param>
/// <param name="Assignments">Column assignments (<c>alias.col = expr</c>), in source order (insert/update).</param>
/// <param name="Filters">WHERE conditions for <c>update</c>/<c>delete</c> (incl. concurrency-token match).</param>
/// <param name="Returning">Optional explicit result shape (003 FR-017); <see langword="null"/> ⇒ default inference.</param>
/// <param name="Preceding">The commands that run before this one, bound with <c>with</c> (003 FR-021/FR-022) or not
/// (070); this model is the last command. Empty for a plain single-command mutation.</param>
/// <param name="Group">The 022 group that holds the mutation, or null.</param>
/// <param name="Conflict">The <c>on conflict</c> of an insert, or null.</param>
/// <param name="NameLocation">Where the mutation is named.</param>
internal sealed record CommandModel(
    string Name,
    CommandKind Kind,
    string RootEntity,
    string Alias,
    EquatableArray<QueryParameter> Parameters,
    EquatableArray<Assignment> Assignments,
    EquatableArray<WhereClause> Filters = default,
    ReturningShape? Returning = null,
    EquatableArray<PrecedingCommand> Preceding = default,
    GroupName? Group = null,
    ConflictClause? Conflict = null,
    LocationInfo? NameLocation = null
)
{
    /// <summary>The list whose items an insert writes a row for (055), or null for an insert of one row.</summary>
    public RowsFromList? Rows { get; init; }

    /// <summary>Where <c>order by</c> orders the returned rows by the item of the list (080); null without one.</summary>
    public LocationInfo? OrderByItem { get; init; }

    /// <summary>The <c>order by</c> terms choosing rows for a bounded <c>update</c>; empty without one.</summary>
    public EquatableArray<OrderTerm> OrderBy { get; init; }

    /// <summary>The <c>take</c> bound of a bounded <c>update</c>, or null.</summary>
    public PageBound? Take { get; init; }

    /// <summary>Where <c>skip locked</c> stands on a bounded <c>update</c>, or null.</summary>
    public LocationInfo? SkipLocked { get; init; }

    /// <summary>Where <c>concurrently</c> stands on a <c>refresh</c> (099), or null.</summary>
    public LocationInfo? Concurrently { get; init; }

    /// <summary>The call, where the command is one (110), and null for every other: it names no entity.</summary>
    public FunctionExpression? Call { get; init; }

    /// <summary>Whether it has no result, not even a count: a <c>refresh</c> (099) or a call (110).</summary>
    public bool GivesNothing => Kind is CommandKind.Refresh or CommandKind.Call;

    /// <summary>
    /// The commands that run after this one, where it is the last of the mutation that gives it a result: those that give
    /// nothing (099, 110), and those whose result a <c>with</c> holds for them.
    /// </summary>
    public EquatableArray<PrecedingCommand> Following { get; init; }

    /// <summary>The other commands of the mutation, in the order they run.</summary>
    public IEnumerable<PrecedingCommand> Others => Preceding.Concat(Following);

    /// <summary>The block <c>atomic</c> (070) that holds the command, or null.</summary>
    public AtomicBlock? Block { get; init; }

    /// <summary>Where the entity it writes is named.</summary>
    public LocationInfo? RootLocation { get; init; }

    /// <summary>Where the alias of the row is declared.</summary>
    public LocationInfo? AliasLocation { get; init; }

    /// <summary>
    /// The alias (035) that stands there where <see cref="RootEntity"/> is the entity it names; null where the entity is
    /// written by its name.
    /// </summary>
    public string? RootAliasName { get; init; }

    /// <summary>Where the group that holds it is named (022).</summary>
    public LocationInfo? GroupLocation { get; init; }

    /// <summary>
    /// Whether the parser left out an assignment of the <c>insert</c> or <c>set</c> block, so that
    /// <see cref="Assignments"/> are not all that was to be written.
    /// </summary>
    public bool LeavesAssignmentsOut { get; init; }

    /// <summary>What the parser could not take of the unit (036).</summary>
    public UnfinishedParts Unfinished { get; init; } = UnfinishedParts.None;

    /// <summary>
    /// Every parameter of the list, those of a type that is none as well, for the rules that do not read the type.
    /// </summary>
    public IEnumerable<QueryParameter> DeclaredParameters => Parameters.Concat(Unfinished.Untyped);

    /// <summary>Whether an assignment of any statement of the unit was left out.</summary>
    public bool WritesLessThanWritten =>
        LeavesAssignmentsOut
        || Conflict is { LeavesAssignmentsOut: true }
        || Others.Any(x => x.Command.WritesLessThanWritten);

    /// <summary>Every assignment written by the user: the command's own and those of <c>else update</c>'s block.</summary>
    public IEnumerable<Assignment> WrittenValues =>
        Conflict is null
            ? Assignments.Where(x => !x.IsCopied)
            : Assignments
                .Where(x => !x.IsCopied)
                .Concat(Conflict.Assignments.Where(x => !x.IsCopied));

    /// <summary>Where the <c>one</c> of its <c>returning</c> stands, which asks for one row at most (114), or null.</summary>
    public LocationInfo? One { get; init; }

    /// <summary>
    /// Whether what it returns is a list: the rows of an insert from a list (055), or every row that an update or a
    /// delete changed, unless it says <c>one</c> (114).
    /// </summary>
    public bool ReturnsRowList =>
        Returning is not null && (Rows is not null || Kind != CommandKind.Insert && One is null);

    /// <summary>
    /// Whether the command may write no row: an insert from a list or that may discard a conflict, or an update or
    /// delete whose condition may match none.
    /// </summary>
    public bool MayWriteNoRow =>
        Kind != CommandKind.Insert || Rows is not null || Conflict is { MayDiscard: true };

    /// <summary>The name of the record a <c>returning</c> list is read into.</summary>
    public string ResultTypeName => GroupName.ResultTypeName(Group, Emit.Naming.ToPascalCase(Name));

    /// <summary>The command with each of the <see cref="Others"/> as <paramref name="map"/> makes it.</summary>
    public CommandModel WithOthers(System.Func<PrecedingCommand, PrecedingCommand> map) =>
        this with
        {
            Preceding = new EquatableArray<PrecedingCommand>([.. Preceding.Select(map)]),
            Following = new EquatableArray<PrecedingCommand>([.. Following.Select(map)]),
        };
}

/// <summary>The <c>from row in list</c> of an insert (055).</summary>
/// <param name="Variable">The name of the item of each row.</param>
/// <param name="Parameter">The parameter that holds the list.</param>
/// <param name="VariableLocation">Where the name of the item is declared.</param>
/// <param name="ParameterLocation">Where the list is named.</param>
internal sealed record RowsFromList(
    string Variable,
    string Parameter,
    LocationInfo VariableLocation,
    LocationInfo ParameterLocation
);

/// <summary>A command of a mutation that is not the one that gives its result, as its own SQL statement. With a name, its result
/// (default: the inserted PK) becomes a C# local referable downstream (003 FR-021/FR-022); without, what it returns is
/// dropped (070).</summary>
/// <param name="Binding">The name of <c>with</c>, a C# local in the generated method, or null. The last command of a
/// block has the name that binds the block.</param>
/// <param name="Command">The write command (insert/update/delete).</param>
/// <param name="NameLocation">Where it is named.</param>
internal sealed record PrecedingCommand(
    string? Binding,
    CommandModel Command,
    LocationInfo? NameLocation = null
)
{
    /// <summary>
    /// Whether the name holds what the block around the command gives (070), so that it is known after the block alone: a call
    /// may follow the command inside of it (110).
    /// </summary>
    public bool NamesItsBlock { get; init; }
}

/// <summary>The shape of an explicit <c>returning</c> clause (003 FR-017) — mirrors <c>select</c>.</summary>
internal enum ReturningKind
{
    /// <summary><c>returning alias</c> — the full immutable entity.</summary>
    Entity,

    /// <summary><c>returning { alias.a, alias.b }</c> — a distinct projection type.</summary>
    Projection,

    /// <summary><c>returning alias.field</c> — a single scalar value.</summary>
    Scalar,

    /// <summary>The columns of a composite key, which a <c>with</c> binding holds; never written (040).</summary>
    Key,
}

/// <summary>
/// A value in a <c>returning</c>, which takes members of the row as they are: <c>name = value</c> (#370), or one that is
/// computed (#407).
/// </summary>
/// <param name="Written">How it starts, as <c>n = …</c> or <c>lower(…)</c>.</param>
/// <param name="Location">Where it starts.</param>
internal sealed record RefusedValue(string Written, LocationInfo Location)
{
    /// <summary>What is told of it (<c>ORM001</c>).</summary>
    /// <param name="example">What may be written, as <c>{ o.id }</c>, where it is known.</param>
    public DiagnosticInfo Refusal(string? example = null) =>
        new(
            DiagnosticDescriptors.SyntaxError,
            Location,
            new EquatableArray<string>([
                "'returning' takes members of the row as they are"
                    + (example is null ? string.Empty : $", as '{example}'")
                    + $", and no '{Written}'; compute the value in C#, or in a query that reads the row",
            ])
        );
}

/// <summary>An explicit mutation <c>returning</c> shape. <see cref="Members"/> is empty for
/// <see cref="ReturningKind.Entity"/>, a single member for <see cref="ReturningKind.Scalar"/>, and the
/// projected members for <see cref="ReturningKind.Projection"/> (FR-008/FR-017).</summary>
internal sealed record ReturningShape(ReturningKind Kind, EquatableArray<SelectedMember> Members)
{
    /// <summary>
    /// The first value that is written in it and that it does not take, or null. The kind and the members
    /// say nothing where there is one.
    /// </summary>
    public RefusedValue? RefusedValue { get; init; }

    /// <summary>
    /// The optional member that is all this returns, or null. Where there may be no row, a null of it would not say
    /// whether there was one.
    /// </summary>
    public SelectedMember? LoneOptionalMember(EntityModel entity) =>
        Kind == ReturningKind.Scalar
        && entity.Properties.Any(x => x.Name == Members[0].Name && x.IsNullable)
            ? Members[0]
            : null;
}

/// <summary>How an assignment changes its member.</summary>
internal enum AssignmentOperator
{
    /// <summary><c>=</c></summary>
    Replace,

    /// <summary><c>+=</c>: adds to the stored value.</summary>
    Add,

    /// <summary><c>-=</c>: subtracts from the stored value.</summary>
    Subtract,
}

/// <summary>A column assignment in a command body: <c>alias.column = value</c>, <c>+=</c> or <c>-=</c>.</summary>
/// <param name="Column">The target column (DSL member name).</param>
/// <param name="Value">The assigned value expression.</param>
/// <param name="Operator">What is done with the value.</param>
/// <param name="Location">Where the operator is.</param>
internal sealed record Assignment(
    string Column,
    CommandValue Value,
    AssignmentOperator Operator,
    LocationInfo Location
)
{
    /// <summary>
    /// Whether it was written with <c>??=</c> (078): an assignment with '=' of the member, or else the value.
    /// </summary>
    public bool IsCoalescing { get; init; }

    /// <summary>The key of <c>alias.map[key] = value</c> (037); null without one.</summary>
    public CommandValue? Key { get; init; }

    /// <summary>Whether more than one <c>[key]</c> was written on the left side (089).</summary>
    public bool HasChainedKeys { get; init; }

    /// <summary>Where <c>overwrite</c> stands before the assignment, or null without the word (029).</summary>
    public LocationInfo? Overwrite { get; init; }

    /// <summary>Where the member it writes is named.</summary>
    public LocationInfo? ColumnLocation { get; init; }

    /// <summary>
    /// The dotted reference key part path in <c>alias.ref.part = value</c> (086); empty for direct member assignment.
    /// </summary>
    public EquatableArray<string> PartPath { get; init; }

    /// <summary>Where the dotted part path starts in <c>alias.ref.part = value</c>, or null (086).</summary>
    public LocationInfo? PartLocation { get; init; }

    /// <summary>Whether this assignment writes one part of a reference (<c>alias.ref.part = value</c>) (086).</summary>
    public bool IsPartAssignment => PartPath.Count > 0;

    /// <summary>The authored assignment target (<c>member</c> or <c>ref.part</c>) (086).</summary>
    public string WrittenTarget =>
        PartPath.Count == 0 ? Column : $"{Column}.{string.Join(".", PartPath)}";

    /// <summary>Whether it was written as <c>matched by member == value</c> of an <c>update</c> (083).</summary>
    public bool IsMatchedBy { get; init; }

    /// <summary>The operator that gives a whole value to the member where this stands, for a message to advise.</summary>
    public string AdvisedOperator => IsMatchedBy ? "==" : "=";

    /// <summary>Whether this assignment was copied from the other branch by <c>same</c> (083).</summary>
    public bool IsCopied { get; init; }
}

/// <summary>The kind of assigned value expression (v1 MVP subset).</summary>
internal enum CommandValueKind
{
    /// <summary>A reference to a declared parameter.</summary>
    Parameter,

    /// <summary>A string literal.</summary>
    StringLiteral,

    /// <summary>A numeric literal.</summary>
    NumberLiteral,

    /// <summary>A reference to a <c>with</c>-bound name (003 FR-021); in a ref/FK context it is the target PK.</summary>
    WithRef,

    /// <summary>Anything else the database has to compute (025).</summary>
    Computed,

    /// <summary><c>null</c>: the value is missing (052).</summary>
    Null,
}

/// <summary>An assigned value: a parameter reference, a literal, a binding, or an expression (FR-008).</summary>
/// <param name="Kind">The value kind.</param>
/// <param name="Text">Parameter name / literal text / binding name; empty for a computed value.</param>
/// <param name="Location">Where a parameter, a binding or a literal is written.</param>
/// <param name="Tree">The expression of a computed value.</param>
internal sealed record CommandValue(
    CommandValueKind Kind,
    string Text,
    LocationInfo Location,
    Expression? Tree = null
);
