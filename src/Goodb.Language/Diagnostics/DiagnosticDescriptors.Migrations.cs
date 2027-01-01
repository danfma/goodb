namespace Goodb.SourceGeneration.Diagnostics;

internal static partial class DiagnosticDescriptors
{
    /// <summary>A migration could not be parsed (031).</summary>
    public static readonly DiagnosticDescriptor MigrationSyntaxError = new(
        id: "ORM230",
        title: "Migration syntax error",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>Two migrations have one number (031).</summary>
    public static readonly DiagnosticDescriptor RepeatedMigrationNumber = new(
        id: "ORM231",
        title: "Two migrations with one number",
        messageFormat: "{0} and {1} both have number {2}. {3}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>The numbers of the migrations leave one out (031).</summary>
    public static readonly DiagnosticDescriptor MissingMigrationNumber = new(
        id: "ORM232",
        title: "Gap in the numbers of migrations",
        messageFormat: "There is no migration {0}: {1}.",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A migration has a name that is none, or that another has (031).</summary>
    public static readonly DiagnosticDescriptor UnusableMigrationName = new(
        id: "ORM233",
        title: "A migration name that cannot be used",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>The lock cannot be read, or does not agree with the directory or the project (031).</summary>
    public static readonly DiagnosticDescriptor MigrationLockMismatch = new(
        id: "ORM234",
        title: "Lock and migrations disagree",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A migration changed since its line of the lock was written (031).</summary>
    public static readonly DiagnosticDescriptor StaleMigrationHash = new(
        id: "ORM235",
        title: "Stale hash in the lock of migrations",
        messageFormat: "{0} changed since its line was written. Run 'goodb migration lock'.",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true
    );

    /// <summary>A statement does not fit the schema that the migrations before it give (031).</summary>
    public static readonly DiagnosticDescriptor StatementDoesNotFit = new(
        id: "ORM236",
        title: "Statement that does not fit the schema",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A <c>todo</c> that a person has not replaced (031).</summary>
    public static readonly DiagnosticDescriptor UndecidedChange = new(
        id: "ORM237",
        title: "Todo left in a migration",
        messageFormat: "Write what this has to do, in place of 'todo'.",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A <c>sql</c> block has no end, two databases disagree about it, or it holds a transaction statement.</summary>
    public static readonly DiagnosticDescriptor InvalidSqlBlock = new(
        id: "ORM238",
        title: "Invalid sql block",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A data statement of a migration does not pass the rules of a mutation (031).</summary>
    public static readonly DiagnosticDescriptor DataStatementDoesNotCompile = new(
        id: "ORM239",
        title: "Data statement that does not compile",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A migration that a database has was changed since (031).</summary>
    public static readonly DiagnosticDescriptor AppliedMigrationChanged = new(
        id: "ORM240",
        title: "Applied migration changed",
        messageFormat: "{0} was applied with another content. Restore the file; write a new migration for the change. "
            + "Only for a file that was converted to a newer syntax and changes nothing else: record the new hashes "
            + "with 'goodb migration mark --converted', which compares the SQL that ran with that of the file (guide: "
            + "Upgrading Syntax In Applied Migrations). Never for a real change.",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A database has a migration that no file has (031).</summary>
    public static readonly DiagnosticDescriptor AppliedMigrationWithoutFile = new(
        id: "ORM241",
        title: "Applied migration without a file",
        messageFormat: "The database has '{0}', which no file has: {1}.",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>The order in which a database got its migrations does not give the schema of the files (031).</summary>
    public static readonly DiagnosticDescriptor OrderDoesNotReplay = new(
        id: "ORM242",
        title: "The order of this database does not replay",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A statement has no SQL for the database that a migration is applied to (031).</summary>
    public static readonly DiagnosticDescriptor NoSqlForDatabase = new(
        id: "ORM243",
        title: "No SQL for this database",
        messageFormat: "{0}: {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>The rows that are there refuse a migration (031).</summary>
    public static readonly DiagnosticDescriptor ExistingRowsRefuse = new(
        id: "ORM244",
        title: "Existing rows refuse",
        messageFormat: "{0} was not applied: {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A migration deletes, and was not allowed to (031).</summary>
    public static readonly DiagnosticDescriptor DestructiveMigration = new(
        id: "ORM245",
        title: "Destructive migration",
        messageFormat: "{0} drops {1}. Run again with --allow-destructive.",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>The history of migrations is that of an earlier version (031).</summary>
    public static readonly DiagnosticDescriptor OlderMigrationHistory = new(
        id: "ORM246",
        title: "History of an older shape",
        messageFormat: "{0} is that of an earlier version. Drop it and run 'goodb migration baseline'.",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A migration <c>without transaction</c> holds what only a transaction could keep whole.</summary>
    public static readonly DiagnosticDescriptor InvalidWithoutTransaction = new(
        id: "ORM247",
        title: "Migration without a transaction",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>The migrations were written by a later version of the language (031).</summary>
    public static readonly DiagnosticDescriptor NewerMigrationLanguage = new(
        id: "ORM248",
        title: "Migrations of a newer language",
        messageFormat: "These migrations need goodb-migrations {0}; this is {1}. Update Goodb.",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>On SQLite, a rebuild or a drop of a table would lose or break something (031).</summary>
    public static readonly DiagnosticDescriptor SqliteWouldLose = new(
        id: "ORM249",
        title: "A rebuild or a drop would lose something",
        messageFormat: "{0} was not applied: {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A database is not one that a baseline can record (031).</summary>
    public static readonly DiagnosticDescriptor BaselineRefused = new(
        id: "ORM250",
        title: "Baseline or mark refused",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A statement of a migration failed when applied (031).</summary>
    public static readonly DiagnosticDescriptor FailedMigrationStatement = new(
        id: "ORM251",
        title: "Statement failed when applied",
        messageFormat: "{0} was not applied: {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A change of the type of a column that has to be written with <c>declare</c> (044).</summary>
    public static readonly DiagnosticDescriptor UnwrittenColumnTypeChange = new(
        id: "ORM255",
        title: "Change of column type to write by hand",
        messageFormat: "'{0}' does not go from a column of type {1} to one of type {2} without refusing or losing values; write it with 'declare'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>An extension is active in another schema than the one declared, or cannot be moved (043).</summary>
    public static readonly DiagnosticDescriptor ExtensionElsewhere = new(
        id: "ORM252",
        title: "Extension in another schema",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>The role that applies has no right to create, move or drop an extension (043).</summary>
    public static readonly DiagnosticDescriptor ExtensionNotAllowed = new(
        id: "ORM253",
        title: "No right over an extension",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>An extension, or one that it requires, is not there to be created (043).</summary>
    public static readonly DiagnosticDescriptor ExtensionNotAvailable = new(
        id: "ORM254",
        title: "Extension that the server does not have",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A policy of the schema that a database does not have for a table of the project (041, 049).</summary>
    public static readonly DiagnosticDescriptor PolicyLacking = new(
        id: "ORM554",
        title: "Table without the policy of its entity",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>An index of the schema that a database does not have, or has as another one (063).</summary>
    public static readonly DiagnosticDescriptor IndexDiffers = new(
        id: "ORM574",
        title: "Index of the database differs",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A migration adopts an index that the database does not have as it says it (063).</summary>
    public static readonly DiagnosticDescriptor AdoptedIndexDiffers = new(
        id: "ORM575",
        title: "Adopted index differs",
        messageFormat: "{0} was not applied: {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM598 — the delete rule, the key or the check time of a foreign key of the database differs from the schema (084, 097).</summary>
    public static readonly DiagnosticDescriptor ForeignKeyRuleDiffers = new(
        id: "ORM598",
        title: "Foreign key of the database differs",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>
    /// ORM645 — a constraint declared by the applied migrations is missing from the database, or is there as a deferrable one;
    /// or a <c>DEFAULT</c> is missing, or is another one (125).
    /// </summary>
    public static readonly DiagnosticDescriptor ConstraintLacking = new(
        id: "ORM645",
        title: "Constraint or default that the database lacks",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM665 — a table or a column of the applied migrations is not in the database (031).</summary>
    public static readonly DiagnosticDescriptor TableLacking = new(
        id: "ORM665",
        title: "Table or column that the database lacks",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
}
