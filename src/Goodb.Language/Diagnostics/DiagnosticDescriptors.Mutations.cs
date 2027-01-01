namespace Goodb.SourceGeneration.Diagnostics;

internal static partial class DiagnosticDescriptors
{
    /// <summary>An insert omits a required (non-optional) member.</summary>
    public static readonly DiagnosticDescriptor MissingRequiredMember = new(
        id: "ORM026",
        title: "Insert is missing a required member",
        messageFormat: "Insert of '{0}' is missing required member '{1}'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    // ORM027 retired — do not reuse.

    /// <summary>A <c>with</c> binding is assigned to a member of another type.</summary>
    public static readonly DiagnosticDescriptor WithBindingTypeMismatch = new(
        id: "ORM044",
        title: "With binding of another type than the member",
        messageFormat: "Mutation '{0}' binds '{1}', {2}, to '{3}', {4}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A <c>with</c> binding returns a whole entity or a projection.</summary>
    public static readonly DiagnosticDescriptor WithBindingNotAValue = new(
        id: "ORM045",
        title: "With binding that is not one value",
        messageFormat: "Mutation '{0}' binds '{1}' to {2}, but a binding holds one value; write 'returning x.<member>'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary><c>into</c> follows a <c>select</c> that builds no object out of named members.</summary>
    public static readonly DiagnosticDescriptor IntoWithoutObject = new(
        id: "ORM059",
        title: "Clause the unit cannot use",
        messageFormat: "Query '{0}' has 'into', which only a shape or a composition can use: write 'select alias {{ member, … }} into Type' or 'select {{ name = alias.member, … }} into Type'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary><c>into</c> follows the one member that stands for the elements of a collection (046).</summary>
    public static readonly DiagnosticDescriptor IntoAfterOneMember = new(
        id: "ORM400",
        title: "'into' after one member",
        messageFormat: "Query '{0}': 'into' names the type of an object, and one member of the elements of '{1}' is a value; write '{1}: {{ … }} into Type'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary><c>into</c> in a query in parentheses whose rows are no member of the result (046).</summary>
    public static readonly DiagnosticDescriptor IntoThatBuildsNothing = new(
        id: "ORM401",
        title: "'into' that builds nothing",
        messageFormat: "Query '{0}' has 'into' in a query in parentheses whose rows are no member of the result; remove it",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A <c>matched by</c> names members that are no key (023 FR-002, 083).</summary>
    public static readonly DiagnosticDescriptor ConflictTargetIsNotAKey = new(
        id: "ORM090",
        title: "Conflict target that is not a key",
        messageFormat: "Mutation '{0}': 'matched by {1}' is not a key of '{2}', which has {3}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>An <c>else update</c> block assigns a member of <c>matched by</c> (023 FR-006, 083).</summary>
    public static readonly DiagnosticDescriptor ConflictKeyAssigned = new(
        id: "ORM091",
        title: "Conflict key assigned on conflict",
        messageFormat: "Mutation '{0}' assigns '{1}', a member of 'matched by', in 'else update'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A <c>with</c> binding holds an insert that may return no row (023 FR-008, 083 FR-017).</summary>
    public static readonly DiagnosticDescriptor IgnoreInBinding = new(
        id: "ORM092",
        title: "Ignore in a binding",
        messageFormat: "Mutation '{0}': the binding '{1}' cannot use a clause that may discard the row, because its value may be missing",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>Something written like an upsert that is not supported (023 FR-010).</summary>
    public static readonly DiagnosticDescriptor UnsupportedUpsert = new(
        id: "ORM093",
        title: "Upsert form not supported",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>An insert or update assigns nothing.</summary>
    public static readonly DiagnosticDescriptor NothingAssigned = new(
        id: "ORM059",
        title: "Clause the unit cannot use",
        messageFormat: "Mutation '{0}' has an empty '{1}' block; assign at least one member",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>An update or a delete returns one optional member, so null would have two meanings (003 FR-017).</summary>
    public static readonly DiagnosticDescriptor ReturningCannotTellNoRow = new(
        id: "ORM150",
        title: "Returning that cannot tell a missing row",
        messageFormat: "Mutation '{0}': 'returning {1}.{2}' of an optional member could not tell a missing value from a row that was not found; write 'returning {{ {1}.{2} }}'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A plain assignment to a member that the database or Goodb fills (029 FR-007, FR-011).</summary>
    public static readonly DiagnosticDescriptor AssignedFilledMember = new(
        id: "ORM158",
        title: "Assignment to a member that is filled",
        messageFormat: "Mutation '{0}' cannot assign '{1}': {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary><c>overwrite</c> where it means nothing (029 FR-006).</summary>
    public static readonly DiagnosticDescriptor MisplacedOverwrite = new(
        id: "ORM159",
        title: "Misplaced overwrite",
        messageFormat: "Mutation '{0}' cannot say 'overwrite' before '{1}': {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary><c>on conflict</c> over a key that the database is still to choose (029 FR-019).</summary>
    public static readonly DiagnosticDescriptor ConflictOverGeneratedKey = new(
        id: "ORM160",
        title: "Conflict that can never happen",
        messageFormat: "Mutation '{0}' can never meet a row on '{1}', which the database chooses at the insert; write 'overwrite' before its assignment or name another key",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>
    /// An <c>on conflict</c> over a key of one member that a function fills at the insert (066), so no row can have it.
    /// </summary>
    public static readonly DiagnosticDescriptor ConflictOverCalledKey = new(
        id: "ORM526",
        title: "Conflict over a key that a function fills",
        messageFormat: "Mutation '{0}' can never meet a row on '{1}', to which '{2}' gives a new value at the insert; assign it or name another key",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM540 — a mode of a block that there is not (070).</summary>
    public static readonly DiagnosticDescriptor UnknownAtomicMode = new(
        id: "ORM540",
        title: "Unknown mode of an atomic block",
        messageFormat: "'mode:' of 'atomic' takes \"transaction\" or \"checkpoint\", not {0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM541 — a block in a block (070).</summary>
    public static readonly DiagnosticDescriptor NestedAtomicBlock = new(
        id: "ORM541",
        title: "Atomic block in an atomic block",
        messageFormat: "A block 'atomic' holds no block: a failure leaves the mutation, so a block in a block would change nothing",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM542 — a block in a query (070).</summary>
    public static readonly DiagnosticDescriptor AtomicBlockInQuery = new(
        id: "ORM542",
        title: "Atomic block in a query",
        messageFormat: "A query holds no block 'atomic': only a mutation writes",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM543 — a block that ends in no command (070).</summary>
    public static readonly DiagnosticDescriptor AtomicBlockWithoutCommand = new(
        id: "ORM543",
        title: "Atomic block without a command to end it",
        messageFormat: "A block 'atomic' ends in a command, which gives what the block gives",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A <c>List</c> parameter whose element is an entity: a list parameter holds only values.</summary>
    public static readonly DiagnosticDescriptor ListParameterOfEntity = new(
        id: "ORM555",
        title: "List parameter of an entity",
        messageFormat: "Parameter '{0}' is a list of the entity '{1}'{2}; a 'List' parameter holds only value types and scalars, or records in a mutation",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM578 — <c>order by</c> on a list insert takes only the alias of its item (080).</summary>
    public static readonly DiagnosticDescriptor OrderInsertByItemOnly = new(
        id: "ORM578",
        title: "Ordered insert takes its item alone",
        messageFormat: "Mutation '{0}': an insert from a list can only be ordered by its item '{1}', without a member, a direction or a second item",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM579 — <c>order by</c> on a command without <c>from … in</c> or without <c>returning</c> (080).</summary>
    public static readonly DiagnosticDescriptor OrderByWithoutOrderedInsert = new(
        id: "ORM579",
        title: "'order by' without an insert from a list and 'returning'",
        messageFormat: "Mutation '{0}': 'order by' stands only after 'returning' of an insert from a list",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM580 — <c>order by</c> the item on an entity without a primary key (080).</summary>
    public static readonly DiagnosticDescriptor OrderedInsertWithoutPrimaryKey = new(
        id: "ORM580",
        title: "Ordered insert into an entity without a primary key",
        messageFormat: "Mutation '{0}': 'order by' the item needs a primary key on '{1}'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM581 — <c>else keep</c> without <c>returning</c> (080, 083).</summary>
    public static readonly DiagnosticDescriptor ConflictKeepWithoutReturning = new(
        id: "ORM581",
        title: "'else keep' without 'returning'",
        messageFormat: "Mutation '{0}': 'else keep' requires 'returning'; without it, write 'else discard'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM582 — a list insert with <c>else keep</c>, or with <c>else update</c> and <c>order by</c>, over an optional target member or partial index (080, 083), or one that leaves out a member of a key whose nulls are the same (101).</summary>
    public static readonly DiagnosticDescriptor ConflictTargetUnreliableInList = new(
        id: "ORM582",
        title: "'matched by' target cannot match every item of a list",
        messageFormat: "Mutation '{0}': {1}, so 'matched by' cannot match every item of the list",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM585 — a mutation of more than one write command that may stay half written without one <c>atomic</c> block (070).</summary>
    public static readonly DiagnosticDescriptor MutationMayStayHalfWritten = new(
        id: "ORM585",
        title: "Mutation that may stay half written",
        messageFormat: "Mutation '{0}': '{1}' stays written if a later command fails outside a transaction, because these commands are not all in one 'atomic' block{2}. Wrap them in 'atomic {{ ... }}' (which costs nothing inside a transaction of the session); the build cannot see a transaction opened by the caller",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true
    );

    /// <summary>ORM590 — <c>matched by</c> or <c>else</c> where the other is missing, or a form that is not there (083).</summary>
    public static readonly DiagnosticDescriptor InvalidMatchedByOrElse = new(
        id: "ORM590",
        title: "Invalid 'matched by' or 'else' clause",
        messageFormat: "Mutation '{0}': {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM591 — <c>except</c> names a member that <c>same</c> would not copy (083).</summary>
    public static readonly DiagnosticDescriptor ExceptedMemberNotCopied = new(
        id: "ORM591",
        title: "'except' names a member that is not copied",
        messageFormat: "Mutation '{0}': 'except {1}.{2}' has no effect because {3}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM592 — the primary key assigned in <c>else update</c> (083).</summary>
    public static readonly DiagnosticDescriptor PrimaryKeyAssignedInElseUpdate = new(
        id: "ORM592",
        title: "Primary key assigned in 'else update'",
        messageFormat: "Mutation '{0}' assigns '{1}', a member of the primary key, in 'else update'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM593 — a change of a stored value copied to a new row by <c>else insert same</c> (083).</summary>
    public static readonly DiagnosticDescriptor StoredValueCopiedToInsert = new(
        id: "ORM593",
        title: "Stored value copied to a new row",
        messageFormat: "Mutation '{0}': '{1}.{2}' reads or modifies the stored row and cannot be copied into 'else insert' by 'same'; assign it in the 'else insert' block or name it in 'except'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM594 — an <c>if</c> that does not read the row, or an <c>else</c> that has no meaning there (083).</summary>
    public static readonly DiagnosticDescriptor InvalidConditionalConflict = new(
        id: "ORM594",
        title: "Invalid condition or fallback in 'else'",
        messageFormat: "Mutation '{0}': {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM650 — invalid, misplaced, repeated, or unsupported <c>order by</c>, <c>take</c>, or <c>skip locked</c> on a command.</summary>
    public static readonly DiagnosticDescriptor InvalidUpdateSelection = new(
        id: "ORM650",
        title: "Invalid 'order by', 'take', or 'skip locked' on a command",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM651 — <c>take</c> combined with <c>matched by … else insert</c>.</summary>
    public static readonly DiagnosticDescriptor UpdateTakeWithMatchedBy = new(
        id: "ORM651",
        title: "'take' cannot be combined with 'matched by'",
        messageFormat: "Mutation '{0}': 'matched by … else insert' targets one row by key and cannot be combined with 'take'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM652 — <c>update</c> with <c>take</c> writing a collection with a table of its own.</summary>
    public static readonly DiagnosticDescriptor UpdateTakeWithCollectionTable = new(
        id: "ORM652",
        title: "'update' with 'take' cannot write a collection table",
        messageFormat: "Mutation '{0}': '{1}' has a table of its own and requires additional statements, so it cannot be written in an 'update' with 'take'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM653 — <c>update</c> with <c>take</c> on an entity without a primary key.</summary>
    public static readonly DiagnosticDescriptor UpdateTakeWithoutPrimaryKey = new(
        id: "ORM653",
        title: "'update' with 'take' requires a primary key",
        messageFormat: "Mutation '{0}': entity '{1}' has no primary key, so 'update' with 'take' cannot identify the chosen rows",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM654 — <c>skip locked</c> on an <c>update</c> in a project that runs on SQLite alone.</summary>
    public static readonly DiagnosticDescriptor UpdateSkipLockedOnSqlite = new(
        id: "ORM654",
        title: "'skip locked' on SQLite",
        messageFormat: "Mutation '{0}' uses 'skip locked', and this project runs on SQLite alone, which has no row lock",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
}
