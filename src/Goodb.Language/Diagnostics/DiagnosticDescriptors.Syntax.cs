namespace Goodb.SourceGeneration.Diagnostics;

internal static partial class DiagnosticDescriptors
{
    /// <summary>A schema/query GoodbQL file could not be parsed.</summary>
    public static readonly DiagnosticDescriptor SyntaxError = new(
        id: "ORM001",
        title: "GoodbQL syntax error",
        messageFormat: "GoodbQL syntax error: {0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A removed 002 construct was used; the message points to the replacement form.</summary>
    public static readonly DiagnosticDescriptor RemovedSyntax = new(
        id: "ORM020",
        title: "Removed GoodbQL syntax",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "The prior GoodbQL grammar was replaced by the LINQ-style query/mutation grammar. Use brace blocks, alias-qualified members, '=' assignment, and C#/TypeScript operators."
    );

    /// <summary>A subject (from/insert/update/delete) was declared without an explicit alias.</summary>
    public static readonly DiagnosticDescriptor MissingAlias = new(
        id: "ORM021",
        title: "Subject is missing an explicit alias",
        messageFormat: "Subject '{0}' must declare an explicit alias such as '{1}'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A member reference uses an alias that was not declared in the unit.</summary>
    public static readonly DiagnosticDescriptor UndeclaredAlias = new(
        id: "ORM022",
        title: "Reference to an undeclared alias",
        messageFormat: "Alias '{0}' is not declared in this unit{1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    // ORM023 retired — do not reuse.

    /// <summary>A member reference was written without an alias qualifier.</summary>
    public static readonly DiagnosticDescriptor UnqualifiedMember = new(
        id: "ORM024",
        title: "Member reference is not alias-qualified",
        messageFormat: "Member '{0}' is read through its alias; write '{1}.{0}'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>Clauses were authored outside the canonical order.</summary>
    public static readonly DiagnosticDescriptor WrongClauseOrder = new(
        id: "ORM025",
        title: "Clauses are out of canonical order",
        messageFormat: "Clause '{0}' is out of order, expected canonical order {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A unit writes <c>@</c> before a name; the prefix belongs to the annotations of the schema.</summary>
    public static readonly DiagnosticDescriptor PrefixedName = new(
        id: "ORM060",
        title: "Name with a prefix",
        messageFormat: "'@{0}' is written '{0}': a parameter or a 'with' binding is used by its name alone",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM105 — a form that annotations replaced, or an annotation where it stood before 038 or 085.</summary>
    public static readonly DiagnosticDescriptor RemovedDeclarationSyntax = new(
        id: "ORM105",
        title: "Removed declaration syntax",
        messageFormat: "{0} was removed; write {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Entity rules belong in a 'rules { ... }' block at the end of the body without '@'; only '@table' stands before an entity. tooling/convert-annotations rewrites a file."
    );

    /// <summary>ORM106 — no annotation has that name.</summary>
    public static readonly DiagnosticDescriptor UnknownAnnotation = new(
        id: "ORM106",
        title: "Unknown annotation",
        messageFormat: "Unknown annotation {0}; did you mean {1}?",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM107 — an annotation that can be there once is there twice.</summary>
    public static readonly DiagnosticDescriptor RepeatedAnnotation = new(
        id: "ORM107",
        title: "Repeated annotation",
        messageFormat: "{0} is written twice on '{1}'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM107 — a rule of an entity that says what another one of it says (#473).</summary>
    public static readonly DiagnosticDescriptor RepeatedRule = new(
        id: "ORM107",
        title: "Repeated rule",
        messageFormat: "{0} says what the one at {1} says, and the database has one of the two; take this one away",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM108 — nothing follows an annotation.</summary>
    public static readonly DiagnosticDescriptor AnnotationWithoutDeclaration = new(
        id: "ORM108",
        title: "Annotation with nothing after it",
        messageFormat: "{0} has no declaration after it",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM109 — arguments an annotation does not take.</summary>
    public static readonly DiagnosticDescriptor WrongAnnotationArguments = new(
        id: "ORM109",
        title: "Wrong annotation arguments",
        messageFormat: "Wrong arguments for {0}: {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A clause or a form of the language that is not built yet (026).</summary>
    public static readonly DiagnosticDescriptor UnsupportedForm = new(
        id: "ORM140",
        title: "Not supported yet",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM380 — what stands before <c>::</c> is not a database.</summary>
    public static readonly DiagnosticDescriptor UnknownDatabase = new(
        id: "ORM380",
        title: "Unknown database",
        messageFormat: "Unknown database '{0}'; the databases are {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM381 — a database before an annotation that says something of the model.</summary>
    public static readonly DiagnosticDescriptor AnnotationTakesNoDatabase = new(
        id: "ORM381",
        title: "Annotation that takes no database",
        messageFormat: "{0} concerns the model and not one database, so it takes no prefix; write {0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM382 — <c>@database::name</c> where no annotation has that name.</summary>
    public static readonly DiagnosticDescriptor UnknownDatabaseAnnotation = new(
        id: "ORM382",
        title: "Unknown annotation of a database",
        messageFormat: "Unknown annotation {0}; the annotations are {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM530 — A text of a schema or of a migration has a carriage return, which Git may change.</summary>
    public static readonly DiagnosticDescriptor CarriageReturnInText = new(
        id: "ORM530",
        title: "Carriage return in a text",
        messageFormat: "This text has a carriage return written in the file, which Git may change when it checks the file out, and the text with it. Add '*{0} text eol=lf' to .gitattributes",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true
    );

    /// <summary>ORM655 — two items on one line with no <c>;</c> between them (090).</summary>
    public static readonly DiagnosticDescriptor MissingItemSeparator = new(
        id: "ORM655",
        title: "Two items on one line without ';'",
        messageFormat: "Two items on one line must be separated by ';' or a new line; put ';' between '{0}' and '{1}', or move '{1}' to the next line",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM656 — a comma used between items inside <c>{ … }</c> instead of a new line or <c>;</c> (090).</summary>
    public static readonly DiagnosticDescriptor CommaBetweenItems = new(
        id: "ORM656",
        title: "Comma between items",
        messageFormat: "A comma separates only items of a list, not items inside a block; write a new line or ';'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
}
