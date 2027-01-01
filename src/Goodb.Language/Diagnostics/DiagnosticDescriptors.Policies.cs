namespace Goodb.SourceGeneration.Diagnostics;

internal static partial class DiagnosticDescriptors
{
    /// <summary>Invalid session value (041).</summary>
    public static readonly DiagnosticDescriptor InvalidSessionValue = new(
        id: "ORM355",
        title: "Invalid session value",
        messageFormat: "Session value '{0}': {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>Session value that no declaration gives (041).</summary>
    public static readonly DiagnosticDescriptor UnknownSessionValue = new(
        id: "ORM356",
        title: "Session value that no declaration gives",
        messageFormat: "'session.{0}' is not a session value of module '{1}'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>Session value where it is not read (041).</summary>
    public static readonly DiagnosticDescriptor SessionValueNotAllowed = new(
        id: "ORM357",
        title: "Session value where it is not read",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>Invalid policy (041).</summary>
    public static readonly DiagnosticDescriptor InvalidPolicy = new(
        id: "ORM358",
        title: "Invalid policy",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>Two names for one policy (041).</summary>
    public static readonly DiagnosticDescriptor TwoPolicyNames = new(
        id: "ORM359",
        title: "Two names for one policy",
        messageFormat: "The policies of entity '{0}' are one in the database, which has one name; it is named '{1}' and '{2}'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>Reference that a policy does not reach (041).</summary>
    public static readonly DiagnosticDescriptor ReferenceOutsidePolicy = new(
        id: "ORM360",
        title: "Reference that a policy does not reach",
        messageFormat: "Reference '{0}' of '{1}': {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true
    );

    /// <summary>Unique value across tenants (041).</summary>
    public static readonly DiagnosticDescriptor UniqueOutsidePolicy = new(
        id: "ORM361",
        title: "Unique value across tenants",
        messageFormat: "{0} of '{1}' over {2} lacks {3}, which its policy compares: a refused insert tells that the value exists where the policy does not reach; {4}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true
    );

    /// <summary><c>across_tenants: true</c> where it silences no <c>ORM361</c> (118).</summary>
    public static readonly DiagnosticDescriptor NeedlessAcrossTenants = new(
        id: "ORM706",
        title: "'across_tenants: true' where no rule crosses tenants",
        messageFormat: "'across_tenants: true' of {0} says nothing in {1}; take it away",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>Invalid role of a policy (065).</summary>
    public static readonly DiagnosticDescriptor InvalidPolicyRole = new(
        id: "ORM520",
        title: "Invalid role of a policy",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A policy for a role without one for every role (065).</summary>
    public static readonly DiagnosticDescriptor PolicyOfRolesAlone = new(
        id: "ORM521",
        title: "A policy for a role without one for every role",
        messageFormat: "Entity '{0}' has a policy 'to:' a role and none for every role, so every other role would read no rows, in silence; write 'postgres::policy(…)' without 'to:' as well",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>Two policies under one name (065).</summary>
    public static readonly DiagnosticDescriptor TwoPoliciesOfOneName = new(
        id: "ORM522",
        title: "Two policies under one name",
        messageFormat: "Two policies of entity '{0}' are named '{1}'; give one another 'name:'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>Role of a policy that is not in the database (065).</summary>
    public static readonly DiagnosticDescriptor UnknownPolicyRole = new(
        id: "ORM523",
        title: "Role of a policy that is not in the database",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>Invalid command of a policy (069).</summary>
    public static readonly DiagnosticDescriptor InvalidPolicyCommand = new(
        id: "ORM535",
        title: "Invalid command of a policy",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>Invalid <c>force:</c> argument of a policy (082).</summary>
    public static readonly DiagnosticDescriptor InvalidPolicyForce = new(
        id: "ORM583",
        title: "Invalid 'force:' of a policy",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>
    /// A collection with a table (048) of an owner with a policy of one command (069): its items would be reached for
    /// every command by a role that has one alone.
    /// </summary>
    public static readonly DiagnosticDescriptor CollectionTableUnderPolicyOfCommand = new(
        id: "ORM552",
        title: "Collection with a table under a policy of one command",
        messageFormat: "'{0}' has a table of its own, and '{1}' has a policy of one command (for: \"{2}\"), which cannot be held on its items; "
            + "keep the collection in a column of '{1}' (without 'table:'), declare the items as an entity with policies of its own, "
            + "or remove 'for:' (which gives that role every command)",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM696 — a <c>policy</c> of every database in a project of SQLite alone (041, 095).</summary>
    public static readonly DiagnosticDescriptor PolicyThatSqliteCannotHold = new(
        id: "ORM696",
        title: "'policy' in a project of SQLite alone",
        messageFormat: "'{0}' has a 'policy', which every database has to hold, and the project runs on SQLite alone (GoodbDatabases), which has no policies and refuses to run with it; "
            + "take it out and compare the session value in the 'where' of each unit, or write 'postgres::policy' if every session on SQLite may read and write every row",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
}
