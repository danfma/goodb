namespace Goodb.SourceGeneration.Diagnostics;

internal static partial class DiagnosticDescriptors
{
    /// <summary>ORM688 — a <c>view</c> whose query it cannot have (099).</summary>
    public static readonly DiagnosticDescriptor InvalidView = new(
        id: "ORM688",
        title: "Invalid view",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM689 — a view where only what has a table may be named: written to, or referred to (099).</summary>
    public static readonly DiagnosticDescriptor ViewIsNoTable = new(
        id: "ORM689",
        title: "View used as a table",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM690 — a server that is older than a view needs, asked before anything is made (099).</summary>
    public static readonly DiagnosticDescriptor ServerWithoutViews = new(
        id: "ORM690",
        title: "Server that is older than a view needs",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM691 — a view of the applied migrations is not in the database, or is not what they made (099).</summary>
    public static readonly DiagnosticDescriptor ViewDiffers = new(
        id: "ORM691",
        title: "View that the database lacks or has otherwise",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM697 — a <c>refresh</c> of what keeps no rows, or one that the database would refuse (099).</summary>
    public static readonly DiagnosticDescriptor InvalidRefresh = new(
        id: "ORM697",
        title: "Invalid refresh",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>
    /// ORM699 — a materialized view reads a table with row level security through what the project does not make, which the
    /// database alone knows (099).
    /// </summary>
    public static readonly DiagnosticDescriptor RowSecurityUnderMaterializedView = new(
        id: "ORM699",
        title: "Materialized view over a table with row level security",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
}
