using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>One statement of a mutation.</summary>
/// <param name="Command">The command it runs.</param>
/// <param name="Root">The entity it writes.</param>
/// <param name="Result">
/// The shape of what it returns: the one written, else what is inferred; null for a count of the rows affected.
/// </param>
/// <param name="Statement">The statement.</param>
/// <param name="Binds">The values it binds, in the order of its parameter numbers.</param>
/// <param name="Omitted">What an insert leaves out, by who fills it; nothing for another command.</param>
internal sealed record PlannedCommand(
    CommandModel Command,
    CatalogEntity Root,
    ReturningShape? Result,
    SqlStatement Statement,
    IReadOnlyList<SqlBind> Binds,
    InsertOmissions Omitted
)
{
    /// <summary>What a row of its result becomes, where it has a part of a reference; null for one read by its members.</summary>
    public ReturnedRow? Returned { get; init; }

    /// <summary>The values of its statement, and of the one that reads the row it keeps (080).</summary>
    public IReadOnlyList<SqlBind> BindsWithKeptRead =>
        Kept is null ? Binds : [.. Binds, .. Kept.Binds];

    /// <summary>The properties of the composite key, where the command returns it (040).</summary>
    public IReadOnlyList<KeyProperty>? Key { get; init; }

    /// <summary>
    /// The shared parts that the caller gives both values of, compared before the statement, or before any where no
    /// value waits for a binding (040).
    /// </summary>
    public IReadOnlyList<SharedPartCheck> Checks { get; init; } = [];

    /// <summary>What it does to the collections with a table of its entity (048), after its statement.</summary>
    public IReadOnlyList<CollectionWrite> Collections { get; init; } = [];

    /// <summary>
    /// The columns of the key of the owner, which the statement returns after those of its result where it writes
    /// collections: each is the one that <see cref="ReferenceColumn.Referenced"/> names.
    /// </summary>
    public IReadOnlyList<ReferenceColumn> OwnerKey { get; init; } = [];

    /// <summary>How many columns of the statement are those of its result.</summary>
    public int ResultColumns { get; init; }

    /// <summary>Whether the command inserts from a list and returns its written rows (055).</summary>
    public bool ReturnsRowsFromList => Command.Rows is not null && Result is not null;

    /// <summary>Whether this step returns a list of rows: an insert from a list, or an update or delete without <c>one</c>.</summary>
    public bool ReturnsRowList => Result is not null && Command.ReturnsRowList;

    /// <summary>Whether this step returns a single row that may be absent (nullable result when terminal).</summary>
    public bool MayReturnNoRow => Result is not null && !ReturnsRowList && Command.MayWriteNoRow;

    /// <summary>Whether it reads a materialized view again (099), which gives nothing.</summary>
    public bool IsRefresh => Command.Kind == CommandKind.Refresh;

    /// <summary>
    /// Whether it takes a lock that ends with its transaction, and no block <c>atomic</c> around it opens one (110).
    /// </summary>
    public bool LocksOutsideOfABlock =>
        Command.Block is null
        && Statement is CallStatement { Call.Function.LocksUntilTheTransactionEnds: true };

    /// <summary>
    /// Whether the command counts its rows (081) and a count of none is a failure, not an answer: an insert that neither
    /// discards a conflict nor has a list, which only the database keeps from writing, as with a trigger.
    /// </summary>
    public bool CountsARowThatHasToBe =>
        Result is null
        && Command is { Kind: CommandKind.Insert, MayWriteNoRow: false }
        && Command.Conflict is not { IsFromUpdate: true };

    /// <summary>
    /// The second statement of <c>on conflict (…) keep</c> (080), which selects the row(s) by the conflict target;
    /// null for every other command.
    /// </summary>
    public KeptLookup? Kept { get; init; }
}

/// <summary>The follow-up SELECT of <c>on conflict (…) keep</c> and the values it binds (080).</summary>
internal sealed record KeptLookup(SqlStatement Statement, IReadOnlyList<SqlBind> Binds);

/// <summary>A statement that is not the one that gives the result, and the name of <c>with</c> that holds its result, if any.</summary>
internal sealed record PlannedStep(string? Binding, PlannedCommand Step);

/// <summary>
/// A mutation that passed its rules: the commands before the one that gives its result in the order they run, then that
/// one, and what follows it.
/// </summary>
internal sealed record PlannedMutation(
    IReadOnlyList<PlannedStep> Preceding,
    PlannedCommand Terminal
)
{
    /// <summary>The databases that have no name for a function that one of its commands calls (042).</summary>
    public IReadOnlyList<UnavailableOn> Unavailable { get; init; } = [];

    /// <summary>Parameters used as row counts in <c>take</c> that must not be negative.</summary>
    public IReadOnlyList<QueryParameter> NonNegative { get; init; } = [];

    /// <summary>Whether any command of the mutation uses <c>skip locked</c> (PostgreSQL only).</summary>
    public bool UsesSkipLocked { get; init; }

    /// <summary>The commands after the one that gives the result, which give the mutation none (099, 110).</summary>
    public IReadOnlyList<PlannedStep> Following { get; init; } = [];

    /// <summary>Whether none of its commands gives it a result: each gives nothing (099, 110), or gives it to a <c>with</c>.</summary>
    public bool GivesNothing => Terminal.Command.GivesNothing;

    /// <summary>Every statement, in the order they run.</summary>
    public IEnumerable<PlannedCommand> Statements =>
        Preceding.Select(x => x.Step).Append(Terminal).Concat(Following.Select(x => x.Step));

    /// <summary>
    /// Whether the mutation requires an active transaction before sending its first statement (070: a checkpoint block).
    /// </summary>
    public bool RequiresTransaction =>
        Statements.Any(x => x.Command.Block is { Mode: AtomicMode.Checkpoint });

    /// <summary>Whether it takes, outside of its blocks, a lock that only a transaction of the session keeps (110).</summary>
    public bool LocksOutsideOfABlock => Statements.Any(x => x.LocksOutsideOfABlock);
}
