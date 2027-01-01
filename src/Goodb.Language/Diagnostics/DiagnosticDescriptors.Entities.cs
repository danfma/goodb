namespace Goodb.SourceGeneration.Diagnostics;

internal static partial class DiagnosticDescriptors
{
    /// <summary>Two members of a generated type have one C# name.</summary>
    public static readonly DiagnosticDescriptor DuplicateMemberName = new(
        id: "ORM028",
        title: "Duplicate member",
        messageFormat: "{0} is declared twice as '{3}' in C#, by '{1}' and '{2}'; {4}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A constraint is applied to a member whose type does not support it (012 FR-009).</summary>
    public static readonly DiagnosticDescriptor ConstraintTypeMismatch = new(
        id: "ORM030",
        title: "Constraint not applicable to member type",
        messageFormat: "Constraint '{0}' cannot be applied to member '{1}' of type '{2}'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A constraint references a member that does not exist on the entity (012 FR-009).</summary>
    public static readonly DiagnosticDescriptor ConstraintUnknownMember = new(
        id: "ORM031",
        title: "Constraint references an unknown member",
        messageFormat: "Constraint references member '{0}', which is not defined on entity '{1}'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>Entity inheritance has a conflict or a cycle (012 FR-008).</summary>
    public static readonly DiagnosticDescriptor InheritanceConflict = new(
        id: "ORM034",
        title: "Inheritance conflict",
        messageFormat: "Entity '{0}' has an inheritance conflict or cycle ({1})",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>An unknown/misshaped annotation, or a constraint/annotation on a reference/collection (012 FR-015/FR-016).</summary>
    public static readonly DiagnosticDescriptor InvalidAnnotationOrTarget = new(
        id: "ORM036",
        title: "Invalid annotation or constraint target",
        messageFormat: "{0}",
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

    /// <summary>A calculation assigned to a member uses a parameter or a binding of its name, and not the member.</summary>
    public static readonly DiagnosticDescriptor NameTakenForMember = new(
        id: "ORM072",
        title: "Calculation that does not read the member it is named after",
        messageFormat: "'{0}' is the {1} here, not the member; {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>An insert or update assigns a member twice.</summary>
    public static readonly DiagnosticDescriptor DuplicateAssignment = new(
        id: "ORM028",
        title: "Duplicate member",
        messageFormat: "Mutation '{0}' assigns the member '{1}' more than once",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A constraint has too few or too many arguments, or one of another form than it takes.</summary>
    public static readonly DiagnosticDescriptor ConstraintArgumentsMismatch = new(
        id: "ORM118",
        title: "Wrong arguments of a constraint",
        messageFormat: "Constraint '{0}' {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A check is not an expression that both databases run alike.</summary>
    public static readonly DiagnosticDescriptor UnrunnableCheck = new(
        id: "ORM132",
        title: "Check that a database cannot run",
        messageFormat: "A check of '{0}' cannot run on both databases: {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM132 where the project runs on PostgreSQL alone (077).</summary>
    public static readonly DiagnosticDescriptor UnrunnableCheckOnPostgreSql = new(
        id: "ORM132",
        title: "Check that PostgreSQL cannot run",
        messageFormat: "A check of '{0}' cannot run on PostgreSQL: {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM133 where the project runs on PostgreSQL alone (077).</summary>
    public static readonly DiagnosticDescriptor EntityWithoutColumnOnPostgreSql = new(
        id: "ORM133",
        title: "Entity without a column",
        messageFormat: "Entity '{0}' has no column, and no insert can write a row of it; give it a member, such as an id",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A concrete entity has no value and no reference to one entity.</summary>
    public static readonly DiagnosticDescriptor EntityWithoutColumn = new(
        id: "ORM133",
        title: "Entity without a column",
        messageFormat: "Entity '{0}' has no column, and SQLite creates no table without one; give it a member, such as an id",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary><c>@generated</c> over a member the database cannot fill (029 FR-001).</summary>
    public static readonly DiagnosticDescriptor InvalidGeneratedMember = new(
        id: "ORM155",
        title: "Member the database cannot fill",
        messageFormat: "'@generated' cannot go on '{0}.{1}': {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary><c>@default</c> over a member that cannot have that default (029 FR-013).</summary>
    public static readonly DiagnosticDescriptor InvalidDefault = new(
        id: "ORM156",
        title: "Member that cannot take that default",
        messageFormat: "'@default' cannot go on '{0}.{1}': {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary><c>@concurrency</c> over a member that no update would change (029 FR-012).</summary>
    public static readonly DiagnosticDescriptor InvalidConcurrencyMember = new(
        id: "ORM157",
        title: "Member that cannot be a version",
        messageFormat: "'@concurrency' cannot go on '{0}.{1}': {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM500 (061).</summary>
    public static readonly DiagnosticDescriptor UnknownCheckLanguage = new(
        id: "ORM500",
        title: "Unknown language of a check",
        messageFormat: "'{0}' is no language of a condition; 'language:' takes \"goql\", which is the default, or \"sql\"",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM501 (061).</summary>
    public static readonly DiagnosticDescriptor SqlCheckWithoutText = new(
        id: "ORM501",
        title: "SQL of a check is a text",
        messageFormat: "with language: \"sql\" the condition is SQL in quotes, as in {0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM502 (061).</summary>
    public static readonly DiagnosticDescriptor SqlCheckWithoutName = new(
        id: "ORM502",
        title: "SQL check without a name",
        messageFormat: "{0} with a condition in SQL takes 'name:', since Goodb reads nothing of the text",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM503 (061).</summary>
    public static readonly DiagnosticDescriptor SqlCheckOutOfParentheses = new(
        id: "ORM503",
        title: "SQL that leaves its parentheses",
        messageFormat: "the SQL of {1} is written in parentheses, and {0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM504 (061).</summary>
    public static readonly DiagnosticDescriptor SqlCheckOfScalar = new(
        id: "ORM504",
        title: "SQL check on a scalar",
        messageFormat: "a check in SQL does not stand on scalar '{0}': its text names a column, and the members of a scalar have columns of different names; write it after the type of a member, or before the entity",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM430 — 'external' without an entity or a view.</summary>
    public static readonly DiagnosticDescriptor ExternalWithoutEntity = new(
        id: "ORM430",
        title: "'external' without an entity or a view",
        messageFormat: "'external' stands before 'entity' or 'view' alone: {0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM431 — Extending an external entity.</summary>
    public static readonly DiagnosticDescriptor ExtendingExternal = new(
        id: "ORM431",
        title: "Extending an external entity",
        messageFormat: "'{0}' extends '{1}', which is external: its table is of another project, and it is no template",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM432 — Managed and external under one name.</summary>
    public static readonly DiagnosticDescriptor ExternalAndManaged = new(
        id: "ORM432",
        title: "Managed and external under one name",
        messageFormat: "Entity '{0}' of module '{1}' is declared both as 'entity' and as 'external entity' ({2}); a project manages a table or it does not",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM433 — A policy on an external entity.</summary>
    public static readonly DiagnosticDescriptor PolicyOnExternalEntity = new(
        id: "ORM433",
        title: "Policy on an external entity",
        messageFormat: "'{0}' is external and takes no policy, its own or inherited: a policy is made on the table, which this project does not alter",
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

    /// <summary>ORM435 — Extending that leads back to itself.</summary>
    public static readonly DiagnosticDescriptor CircularExtending = new(
        id: "ORM435",
        title: "Extending that leads back to itself",
        messageFormat: "'{0}' extends itself, through {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM436 — External table that differs from its declaration.</summary>
    public static readonly DiagnosticDescriptor ExternalTableDiffers = new(
        id: "ORM436",
        title: "External table that differs from its declaration",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM620 — a member declared after the <c>rules</c> block of an entity or trait (085).</summary>
    public static readonly DiagnosticDescriptor MemberAfterRulesBlock = new(
        id: "ORM620",
        title: "Member declared after 'rules'",
        messageFormat: "Member '{0}' cannot follow the 'rules' block of '{1}'; move it above 'rules'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM621 — a second <c>rules</c> block on the same entity or trait (085).</summary>
    public static readonly DiagnosticDescriptor DuplicateRulesBlock = new(
        id: "ORM621",
        title: "Second 'rules' block",
        messageFormat: "'{0}' already has a 'rules' block; put every rule in one 'rules {{ ... }}' block at the end of the body",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM622 — an empty <c>rules</c> block (085).</summary>
    public static readonly DiagnosticDescriptor EmptyRulesBlock = new(
        id: "ORM622",
        title: "Empty 'rules' block",
        messageFormat: "The 'rules' block of '{0}' has no rules; remove the empty block",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM623 — a rule in <c>rules</c> that names one own member alone and belongs on that member (085).</summary>
    public static readonly DiagnosticDescriptor RuleBelongsOnMember = new(
        id: "ORM623",
        title: "Rule belongs on its member",
        messageFormat: "'{0}' names one member of '{1}' alone; write '{2}' on '{3}' instead",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM624 — <c>where:</c> or <c>include:</c> written on a member annotation instead of in <c>rules</c> (085).</summary>
    public static readonly DiagnosticDescriptor MemberAnnotationBelongsInRules = new(
        id: "ORM624",
        title: "Annotation option belongs in 'rules'",
        messageFormat: "'{0}' on '{1}.{2}' uses '{3}:'; write '{4}' in the 'rules' block of '{1}' instead",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM684 — invalid <c>@checked_at</c> argument or target (097).</summary>
    public static readonly DiagnosticDescriptor InvalidCheckedAt = new(
        id: "ORM684",
        title: "Invalid '@checked_at'",
        messageFormat: "'@checked_at' on '{0}': {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM685 — <c>@checked_at(commit)</c> beside <c>@when_deleted(restrict)</c> (097).</summary>
    public static readonly DiagnosticDescriptor CheckedAtCommitWithRestrict = new(
        id: "ORM685",
        title: "'@checked_at(commit)' with '@when_deleted(restrict)'",
        messageFormat: "'{0}.{1}' has '@checked_at(commit)' and '@when_deleted(restrict)', and 'restrict' always refuses the delete at once; leave '@when_deleted' out to have the delete checked at the commit too, or leave '@checked_at(commit)' out",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
}
