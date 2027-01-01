namespace Goodb.SourceGeneration.Diagnostics;

internal static partial class DiagnosticDescriptors
{
    /// <summary>ORM508 — a member that cannot be in an index (063).</summary>
    public static readonly DiagnosticDescriptor UnindexableMember = new(
        id: "ORM508",
        title: "A member that cannot be in an index",
        messageFormat: "'{0}' cannot be in an index of '{1}': {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM509 — a condition that no index can have (063).</summary>
    public static readonly DiagnosticDescriptor InvalidIndexCondition = new(
        id: "ORM509",
        title: "A condition that no index can have",
        messageFormat: "The index of '{0}' cannot have this condition: {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM510 — an option that an index cannot take, or that changes nothing (063, 101).</summary>
    public static readonly DiagnosticDescriptor InvalidIndexOption = new(
        id: "ORM510",
        title: "An access method, include, nulls or database that an index cannot take",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM511 — condition of no partial unique index (063).</summary>
    public static readonly DiagnosticDescriptor ConflictConditionOfNoIndex = new(
        id: "ORM511",
        title: "Condition of no partial unique index",
        messageFormat: "Mutation '{0}': no partial unique index of '{1}' over ({2}) has this 'where'{3}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM512 — two partial unique indexes fit the conflict target (063, 083).</summary>
    public static readonly DiagnosticDescriptor AmbiguousConflictIndex = new(
        id: "ORM512",
        title: "Two partial unique indexes fit the conflict target",
        messageFormat: "Mutation '{0}': 'matched by {1}' fits more than one partial unique index of '{2}'; {3}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM551 — an index on an external entity (049, 063).</summary>
    public static readonly DiagnosticDescriptor IndexOnExternalEntity = new(
        id: "ORM551",
        title: "Index on an external entity",
        messageFormat: "'{0}' is external and takes no index and no 'postgres::no_overlap', its own or inherited: this project does not make its table. A partial 'unique' is taken, for a table that has that index",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    // ORM513 retired — do not reuse.

    /// <summary>ORM514 — a condition on a conflict target that is a constraint (063, 083).</summary>
    public static readonly DiagnosticDescriptor ConditionOnAKey = new(
        id: "ORM514",
        title: "A condition on a conflict target that is a constraint",
        messageFormat: "Mutation '{0}': 'matched by {1}' is a key of '{2}', which is no partial index and takes no 'where'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM692 — an argument of the call of an index that is neither a member nor a literal (101).</summary>
    public static readonly DiagnosticDescriptor IndexCallArgument = new(
        id: "ORM692",
        title: "Argument of the call of an index that is no member and no literal",
        messageFormat: "an index calls '{0}' with members of the entity and with literals alone, as in 'lower(email)': no expression, no other call, no session value and no part of a reference",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>
    /// ORM705 — a <c>unique</c> with and one without <c>distinct_nulls: false</c> over the same members (#373). A warning:
    /// nothing in GoodbQL needs both, and a foreign key that is written in SQL may need the constraint.
    /// </summary>
    public static readonly DiagnosticDescriptor UniqueWithAndWithoutSameNulls = new(
        id: "ORM705",
        title: "'unique' with and without 'distinct_nulls: false' over the same members",
        messageFormat: "{0} over {1} is needless beside the one with 'distinct_nulls: false' at {2}, which holds all that this one "
            + "does; with both, a missing value in 'matched by' updates the row on PostgreSQL and is refused on SQLite: "
            + "keep one of the two",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true
    );
}
