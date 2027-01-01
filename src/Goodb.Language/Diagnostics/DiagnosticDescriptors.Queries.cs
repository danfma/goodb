namespace Goodb.SourceGeneration.Diagnostics;

internal static partial class DiagnosticDescriptors
{
    /// <summary>A query selects an entity that is not defined in any schema of the same module.</summary>
    public static readonly DiagnosticDescriptor UnknownQueryEntity = new(
        id: "ORM010",
        title: "Query targets an undefined entity",
        messageFormat: "Query '{0}' selects entity '{1}', which is not defined in the schema",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A query references a column that does not exist on the selected entity.</summary>
    public static readonly DiagnosticDescriptor UnknownQueryColumn = new(
        id: "ORM011",
        title: "Unknown member",
        messageFormat: "'{0}' references unknown member '{1}' of entity '{2}'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A name alone is neither a parameter nor a <c>with</c> binding of the unit.</summary>
    public static readonly DiagnosticDescriptor UnknownName = new(
        id: "ORM012",
        title: "Unknown name",
        messageFormat: "'{0}' uses '{1}', which is not a parameter or a 'with' binding of it{2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A unit compares or sorts by a member whose type does not support it (020).</summary>
    public static readonly DiagnosticDescriptor UnsupportedComparison = new(
        id: "ORM041",
        title: "Unsupported comparison",
        messageFormat: "Member '{0}' is {1}, but '{2}' {3}; {4}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A comparison says the same on both sides.</summary>
    public static readonly DiagnosticDescriptor ComparedWithItself = new(
        id: "ORM070",
        title: "Comparison of a value with itself",
        messageFormat: "{0} is compared with itself, which is the same for every row{1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A condition joined by <c>&amp;&amp;</c> at the top of a <c>where</c> reads no member of the row.</summary>
    public static readonly DiagnosticDescriptor ConditionWithoutMember = new(
        id: "ORM071",
        title: "Condition that reads no member",
        messageFormat: "In '{0}', a condition of 'where {2}' reads no member of '{1}', so it keeps or drops every row alike; a member is read through its alias, as in '{3}'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A parameter of a mutation has a default (016 FR-013, 100).</summary>
    public static readonly DiagnosticDescriptor DefaultInMutation = new(
        id: "ORM062",
        title: "Default of a parameter in a mutation",
        messageFormat: "Parameter '{0}' cannot have a default in a mutation; an argument that is forgotten would widen the affected rows or write a different value",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>Parameters keep the declared order, so those with a default come last (016 FR-022, 100).</summary>
    public static readonly DiagnosticDescriptor RequiredAfterDefault = new(
        id: "ORM063",
        title: "Parameter without a default after one with a default",
        messageFormat: "Parameter '{0}' has no default, so it must be declared before every parameter that has one",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A parameter that is null when left out is used where that would not remove the clause (016 FR-013, 100).</summary>
    public static readonly DiagnosticDescriptor MissingWithoutWhen = new(
        id: "ORM061",
        title: "Parameter that may be missing in a clause that does not depend on it",
        messageFormat: "Parameter '{0}' may be missing, so the clause has to depend on it; write '{1}'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>An operand does not fit where it is written (016 FR-007).</summary>
    public static readonly DiagnosticDescriptor InvalidOperand = new(
        id: "ORM065",
        title: "Invalid expression",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A <c>when</c> names something that cannot be missing (016 FR-012, 100).</summary>
    public static readonly DiagnosticDescriptor InvalidGuard = new(
        id: "ORM069",
        title: "Invalid when",
        messageFormat: "'when {0}' names something that is not a parameter of a query that may be missing, as 'name: String?' is",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A unit changes the case of a text, which SQLite does for ASCII letters only (025 FR-011).</summary>
    public static readonly DiagnosticDescriptor AsciiOnlyCase = new(
        id: "ORM066",
        title: "Case changed for ASCII letters only on SQLite",
        messageFormat: "'{0}' changes only ASCII letters on SQLite, and every letter on PostgreSQL",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true
    );

    /// <summary>A <c>skip</c> or <c>take</c> without <c>order by</c> (016 FR-014).</summary>
    public static readonly DiagnosticDescriptor UnorderedPage = new(
        id: "ORM067",
        title: "Page without an order",
        messageFormat: "Query '{0}' takes a page without 'order by', so which rows it holds is not deterministic",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true
    );

    /// <summary>A negative number in <c>skip</c>, <c>take</c> or <c>pick</c>, or as the default of its parameter.</summary>
    public static readonly DiagnosticDescriptor NegativePageBound = new(
        id: "ORM068",
        title: "Negative page bound",
        messageFormat: "'{0}' does not take a negative number",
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

    /// <summary>A member of the optional side of a <c>left join</c> read as if the row were always there.</summary>
    public static readonly DiagnosticDescriptor MissingConditionalAccess = new(
        id: "ORM141",
        title: "Member of an optional side without conditional access",
        messageFormat: "'{0}' may have no row, as the optional side of a 'left join'; write '{0}?.{1}'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary><c>?.</c> where nothing is optional.</summary>
    public static readonly DiagnosticDescriptor NeedlessConditionalAccess = new(
        id: "ORM142",
        title: "Needless conditional access",
        messageFormat: "'?.' is only written after the alias of a 'left join'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A collection or an aggregate where it cannot be.</summary>
    public static readonly DiagnosticDescriptor InvalidCollectionUse = new(
        id: "ORM143",
        title: "Invalid use of a collection",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>The order of a <c>distinct</c> result by something it does not return.</summary>
    public static readonly DiagnosticDescriptor UnselectedDistinctKey = new(
        id: "ORM144",
        title: "Order key that distinct does not select",
        messageFormat: "'order by' of a 'distinct' result takes a value that is selected",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A query without from that uses a form that belongs to rows (042, 056).</summary>
    public static readonly DiagnosticDescriptor SelectWithoutFrom = new(
        id: "ORM375",
        title: "Query without from",
        messageFormat: "Query '{0}' has no 'from': {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM490 — a row lock that is not well formed (059).</summary>
    public static readonly DiagnosticDescriptor InvalidRowLock = new(
        id: "ORM490",
        title: "Invalid row lock",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM491 — a query whose rows are not those of its tables (059).</summary>
    public static readonly DiagnosticDescriptor QueryCannotLock = new(
        id: "ORM491",
        title: "Query that cannot lock its rows",
        messageFormat: "Query '{0}' cannot lock rows: {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM492 — a row lock in parentheses or in a command (059).</summary>
    public static readonly DiagnosticDescriptor MisplacedRowLock = new(
        id: "ORM492",
        title: "Row lock where there is none",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM493 — a row that a lock names and that cannot be locked (059, 121).</summary>
    public static readonly DiagnosticDescriptor UnlockableName = new(
        id: "ORM493",
        title: "Row that cannot be locked",
        messageFormat: "Query '{0}' cannot lock '{1}': {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM494 — a row lock where the project runs on SQLite alone (059).</summary>
    public static readonly DiagnosticDescriptor RowLockWithoutDatabase = new(
        id: "ORM494",
        title: "Row lock on SQLite",
        messageFormat: "Query '{0}' locks rows, and this project runs on SQLite alone, which has no row lock",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM434 — Alias with the name of a module.</summary>
    public static readonly DiagnosticDescriptor AliasNamedAsModule = new(
        id: "ORM434",
        title: "Alias with the name of a module",
        messageFormat: "'{0}' is an alias, and the unit writes the module '{0}' in front of a name; rename the alias",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM584 — <c>stream</c> before a query without <c>from</c> or before a <c>mutation</c> (081).</summary>
    public static readonly DiagnosticDescriptor InvalidStreamModifier = new(
        id: "ORM584",
        title: "Invalid 'stream' modifier",
        messageFormat: "'stream' is only valid before a query with 'from'; {0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM610 — invalid argument or missing <c>select</c> for an aggregate function (087).</summary>
    public static readonly DiagnosticDescriptor InvalidAggregateArgument = new(
        id: "ORM610",
        title: "Invalid aggregate argument",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM611 — incompatible value type for an aggregate function (087).</summary>
    public static readonly DiagnosticDescriptor InvalidAggregateValueType = new(
        id: "ORM611",
        title: "Invalid aggregate value type",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM612 — an aggregate function used where aggregates are not allowed (087), or a <c>when</c> inside one of a write (104).</summary>
    public static readonly DiagnosticDescriptor AggregateNotAllowedHere = new(
        id: "ORM612",
        title: "Aggregate not allowed here",
        messageFormat: "'{0}' is not allowed in {1}: {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM613 — unsupported aggregate or query over a column-stored collection of values (087).</summary>
    public static readonly DiagnosticDescriptor AggregateOnValueCollection = new(
        id: "ORM613",
        title: "Unsupported aggregate on a collection of values",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM615 — invalid <c>group … by … into …</c> clause syntax, placement, or duplicate keys (087).</summary>
    public static readonly DiagnosticDescriptor InvalidGroupClause = new(
        id: "ORM615",
        title: "Invalid 'group' clause",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM616 — invalid grouping key or grouped row payload in <c>group … by … into …</c> (087).</summary>
    public static readonly DiagnosticDescriptor InvalidGroupKeyOrRows = new(
        id: "ORM616",
        title: "Invalid grouping key or grouped rows",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM617 — pre-group name read after <c>into g</c>, or <c>g</c>/entity collection selected after <c>group</c> (087).</summary>
    public static readonly DiagnosticDescriptor InvalidGroupScopeUse = new(
        id: "ORM617",
        title: "Invalid use of grouped scope",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM618 — unsupported clause or nested query inside a query over a group <c>g</c> (087).</summary>
    public static readonly DiagnosticDescriptor UnsupportedGroupQueryClause = new(
        id: "ORM618",
        title: "Unsupported clause in query over a group",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM619 — row-level aggregate written without <c>group</c>, or invalid group-level aggregate use (087).</summary>
    public static readonly DiagnosticDescriptor AggregateWithoutGroup = new(
        id: "ORM619",
        title: "Aggregate requires a group or rowless query",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM640 — a use of <c>each</c> outside the argument of <c>sum</c>, <c>average</c>, <c>min</c> or <c>max</c> (087).</summary>
    public static readonly DiagnosticDescriptor EachOutsideAggregate = new(
        id: "ORM640",
        title: "'each' used where it is not taken",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM641 — <c>each</c> after what is no collection (087).</summary>
    public static readonly DiagnosticDescriptor EachOfNoCollection = new(
        id: "ORM641",
        title: "'each' after what is not a collection",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM642 — something other than exactly one member after <c>each</c> (087).</summary>
    public static readonly DiagnosticDescriptor EachTakesOneMember = new(
        id: "ORM642",
        title: "More than one member after 'each'",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM643 — <c>each</c> with no member after it (087).</summary>
    public static readonly DiagnosticDescriptor EachWithoutMember = new(
        id: "ORM643",
        title: "'each' without a member",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM644 — a key of a group named <c>each</c> (087).</summary>
    public static readonly DiagnosticDescriptor GroupKeyNamedEach = new(
        id: "ORM644",
        title: "Group key named 'each'",
        messageFormat: "a key of a group cannot be named 'each', which stands for each row of the group; give the key another name, as in 'by key = …'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM667 — <c>pick n per key</c> without an <c>order by</c> before it (094).</summary>
    public static readonly DiagnosticDescriptor UnorderedPick = new(
        id: "ORM667",
        title: "'pick' without an order",
        messageFormat: "Query '{0}' picks rows of each key without an 'order by' before 'pick', so which ones it keeps is not deterministic; write 'order by …' before it",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM679 — a <c>pick n per key</c> that cannot be read, or a key that it cannot take (094).</summary>
    public static readonly DiagnosticDescriptor InvalidPick = new(
        id: "ORM679",
        title: "Invalid 'pick'",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM712 — an <c>order by</c> whose <c>after</c> is no position of one row (122).</summary>
    public static readonly DiagnosticDescriptor InvalidPosition = new(
        id: "ORM712",
        title: "Invalid 'after' in an 'order by'",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM686 — queries of one source whose members do not match (098).</summary>
    public static readonly DiagnosticDescriptor UnmatchedQueryMembers = new(
        id: "ORM686",
        title: "The queries of a source do not have the same members",
        messageFormat: "Query '{0}' reads several queries as one list, whose members match by name and type: {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM687 — a query that cannot be the source of another one as it selects (098).</summary>
    public static readonly DiagnosticDescriptor InvalidSourceQuery = new(
        id: "ORM687",
        title: "A query in parentheses does not select what a source is made of",
        messageFormat: "Query '{0}' reads a query as its source, which selects values with a name: {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM698 — a <c>where</c> and its <c>or where</c> are all always part of the query (102).</summary>
    public static readonly DiagnosticDescriptor AlternativesWithoutWhen = new(
        id: "ORM698",
        title: "'or where' where no filter is left out",
        messageFormat: "'or where' is for filters that a 'when' leaves out, and none of these has one; write 'where {0}'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM707 — nothing proves that a <c>select one</c> or a <c>returning one</c> is of one row (114).</summary>
    public static readonly DiagnosticDescriptor OneWithoutProof = new(
        id: "ORM707",
        title: "'one' of what may be several rows",
        messageFormat: "{0} may give several {1}, and 'one' takes one at most; {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM708 — <c>one</c> where the number of rows is not its to say (114).</summary>
    public static readonly DiagnosticDescriptor OneWithoutChoice = new(
        id: "ORM708",
        title: "'one' where there is no choice",
        messageFormat: "'one' has no place here: {0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM709 — <c>select one</c> is also of a row or of a value named <c>one</c> (114).</summary>
    public static readonly DiagnosticDescriptor OneOfTwoReadings = new(
        id: "ORM709",
        title: "'one' that is also a name",
        messageFormat: "'{0} one' asks for one row at most, and 'one' is also the name of a {1} here; give the {1} another name",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM711 — an <c>on</c> that says again what a reference or a collection says (120).</summary>
    public static readonly DiagnosticDescriptor RepeatedRelation = new(
        id: "ORM711",
        title: "'on' that says a relation again",
        messageFormat: "Query '{0}': '{1}' already says how the two are joined; write '{2}'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
}
