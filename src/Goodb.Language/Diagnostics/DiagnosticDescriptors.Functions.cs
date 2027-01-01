namespace Goodb.SourceGeneration.Diagnostics;

internal static partial class DiagnosticDescriptors
{
    /// <summary>A declaration of a function that cannot be used (042).</summary>
    public static readonly DiagnosticDescriptor InvalidFunctionDeclaration = new(
        id: "ORM370",
        title: "Invalid function declaration",
        messageFormat: "{0}: {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A name that a function cannot have (042).</summary>
    public static readonly DiagnosticDescriptor FunctionNameTaken = new(
        id: "ORM371",
        title: "Function name taken",
        messageFormat: "'{0}' cannot be the name of {1}: {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A call of a function that is not declared (042).</summary>
    public static readonly DiagnosticDescriptor UnknownFunction = new(
        id: "ORM372",
        title: "Unknown function",
        messageFormat: "Unit '{0}' calls '{1}', which is not declared{2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>Arguments that do not fit a function (042).</summary>
    public static readonly DiagnosticDescriptor FunctionArguments = new(
        id: "ORM373",
        title: "Arguments that do not fit the function",
        messageFormat: "Unit '{0}' cannot call '{1}': {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A call where none is allowed (042).</summary>
    public static readonly DiagnosticDescriptor FunctionNotCalledHere = new(
        id: "ORM374",
        title: "Function not called here",
        messageFormat: "'{0}' is not called in {1}: {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>An argument of the call of a <c>@default</c> is no literal (066).</summary>
    public static readonly DiagnosticDescriptor DefaultCallArgument = new(
        id: "ORM525",
        title: "Argument of a default that is no literal",
        messageFormat: "'@default' calls '{0}' with literals alone, a text, a number, 'true' or 'false': no member of the row, no session value and no other call",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM614 — a schema <c>function</c> declared with an aggregate function name (087).</summary>
    public static readonly DiagnosticDescriptor FunctionNamedAsAggregate = new(
        id: "ORM614",
        title: "Function has the name of an aggregate",
        messageFormat: "'{0}' cannot be the name of a function: it is an aggregate function of the language",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM700 — the body of a function reads something else than its parameters (103).</summary>
    public static readonly DiagnosticDescriptor FunctionBodyOnlyComputes = new(
        id: "ORM700",
        title: "Function body that does more than compute",
        messageFormat: "{0}; the body of a function only computes, with its parameters, its 'let's, literals and other functions",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM701 — a function that is written in GoodbQL calls itself (103).</summary>
    public static readonly DiagnosticDescriptor FunctionCallsItself = new(
        id: "ORM701",
        title: "Function that calls itself",
        messageFormat: "{0} calls itself: {1}; its body is written where it is called, which would never end",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM702 — the body of a function is not of the type that is declared (103).</summary>
    public static readonly DiagnosticDescriptor FunctionResultMismatch = new(
        id: "ORM702",
        title: "Function body of another type than its result",
        messageFormat: "{0} is declared to give {1}, and its body gives {2}; {3}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM703 — a value that may change is read twice and cannot be computed once (103, 107).</summary>
    public static readonly DiagnosticDescriptor ArgumentNotHeld = new(
        id: "ORM703",
        title: "Value that would be computed more than once",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM704 — what a call becomes is too large (103).</summary>
    public static readonly DiagnosticDescriptor FunctionCallTooLarge = new(
        id: "ORM704",
        title: "Function call that becomes too large",
        messageFormat: "The call of '{0}' becomes too large to be written in the statement: {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM710 — a computed member that the database cannot keep (116).</summary>
    public static readonly DiagnosticDescriptor InvalidStoredMember = new(
        id: "ORM710",
        title: "Computed member that the database cannot keep",
        messageFormat: "The database cannot keep '{0}': {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
}
