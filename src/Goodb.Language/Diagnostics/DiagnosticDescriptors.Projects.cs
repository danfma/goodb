namespace Goodb.SourceGeneration.Diagnostics;

internal static partial class DiagnosticDescriptors
{
    /// <summary>Two members of the same entity resolve to the same database column name.</summary>
    public static readonly DiagnosticDescriptor NameCollision = new(
        id: "ORM013",
        title: "Database name collision",
        messageFormat: "Entity '{0}' members '{1}' and '{2}' both come to the column '{3}'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Name the column of one of the members with @column(\"…\"), or rename it, so each column has a distinct database name."
    );

    /// <summary>A parameter or binding name the generated method cannot declare (016 FR-023).</summary>
    public static readonly DiagnosticDescriptor UnusableName = new(
        id: "ORM064",
        title: "Unusable name",
        messageFormat: "'{0}' cannot be used as a name: {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A unit names an entity that its module does not declare and several other modules do.</summary>
    public static readonly DiagnosticDescriptor AmbiguousEntity = new(
        id: "ORM043",
        title: "Entity name declared by more than one module",
        messageFormat: "'{0}' targets the entity '{1}', which is declared in more than one module ({2}); write the module in front of it, as '{3}'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A type of values is named that the module does not declare and several other modules do (049).</summary>
    public static readonly DiagnosticDescriptor AmbiguousType = new(
        id: "ORM043",
        title: "Type name declared by more than one module",
        messageFormat: "'{0}' names the type '{1}', which is declared in more than one module ({2}); write the module in front of it, as '{3}'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A name that files of one module declare differently, written where neither declares it (049).</summary>
    public static readonly DiagnosticDescriptor DivergentDeclaration = new(
        id: "ORM043",
        title: "Name declared differently by files of a module",
        messageFormat: "'{0}' names '{1}', which files of module '{2}' declare differently; declare it once, or in the file that writes it",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A <c>group</c> is declared inside another.</summary>
    public static readonly DiagnosticDescriptor NestedGroup = new(
        id: "ORM051",
        title: "Group inside a group",
        messageFormat: "Group '{0}' holds another group; groups have one level",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A <c>group</c> name is not snake_case.</summary>
    public static readonly DiagnosticDescriptor GroupNameNotSnakeCase = new(
        id: "ORM052",
        title: "Group name that is not snake_case",
        messageFormat: "Group '{0}' is not named in snake_case; its name becomes a property of the session, so write it in lower case with underscores",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A group and a unit outside any group have the same C# name.</summary>
    public static readonly DiagnosticDescriptor GroupNamedLikeUnit = new(
        id: "ORM053",
        title: "Group and unit of one name",
        messageFormat: "Group '{0}' and the unit '{1}' outside any group are both session members of one name",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A type generated for a group has a name that is taken.</summary>
    public static readonly DiagnosticDescriptor GroupTypeNameTaken = new(
        id: "ORM054",
        title: "Type of a group already taken",
        messageFormat: "Group '{0}' needs the type name '{1}', which is already taken; rename the group or the entity",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A group is named like a member of the session.</summary>
    public static readonly DiagnosticDescriptor GroupHidesSessionMember = new(
        id: "ORM055",
        title: "Group named like a member of the session",
        messageFormat: "Group '{0}' cannot be reached: the session already has a member '{1}'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A unit outside any group is named like a member of the session, which C# binds first.</summary>
    public static readonly DiagnosticDescriptor UnitHidesSessionMember = new(
        id: "ORM055",
        title: "Unit named like a member of the session",
        messageFormat: "Unit '{0}' cannot be reached: the session already has a member '{1}'; rename it",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A unit of a group has a name the group itself uses.</summary>
    public static readonly DiagnosticDescriptor ReservedUnitName = new(
        id: "ORM056",
        title: "Reserved unit name in a group",
        messageFormat: "Unit '{0}' of group '{1}' cannot be called '{2}': the group already uses that name",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>Two units of a group have the same C# name.</summary>
    public static readonly DiagnosticDescriptor DuplicateGroupUnit = new(
        id: "ORM057",
        title: "Two units of one name",
        messageFormat: "Group '{0}' declares '{1}' more than once, counting all its files; rename one of them",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A module declares an entity more than once.</summary>
    public static readonly DiagnosticDescriptor DuplicateEntity = new(
        id: "ORM013",
        title: "Database name collision",
        messageFormat: "{3} '{0}' is declared more than once in module '{1}', in {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>Two entities would be one table on SQLite.</summary>
    public static readonly DiagnosticDescriptor SharedTableName = new(
        id: "ORM013",
        title: "Database name collision",
        messageFormat: "Entities {0} are both the table '{1}' on SQLite, which has no schemas and ignores case; rename one of them",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>Two entities would be one table on PostgreSQL, and not on SQLite.</summary>
    public static readonly DiagnosticDescriptor SharedSchemaTableName = new(
        id: "ORM013",
        title: "Database name collision",
        messageFormat: "Entities {0} are both the table '{1}' on PostgreSQL; rename one of them",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>The files of one module give it different database schemas.</summary>
    public static readonly DiagnosticDescriptor ModuleSchemaDisagreement = new(
        id: "ORM100",
        title: "Module given two database schemas",
        messageFormat: "The files of module '{0}' do not agree on its database schema: {1}; write the same @schema(\"…\") in each file that declares its entities",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A file declares something without saying first which module it belongs to.</summary>
    public static readonly DiagnosticDescriptor MissingModule = new(
        id: "ORM095",
        title: "Missing module declaration",
        messageFormat: "A GoodbQL file declares its module first; add 'module <name>' at the top of the file",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A member or a unit has a name that the generated C# cannot use.</summary>
    public static readonly DiagnosticDescriptor NameCSharpCannotTake = new(
        id: "ORM115",
        title: "Name that C# cannot take",
        messageFormat: "'{0}' cannot be the name of {1}: {2}; {3}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A column is named like one that PostgreSQL adds to every table.</summary>
    public static readonly DiagnosticDescriptor SystemColumnName = new(
        id: "ORM116",
        title: "Column named like a system column of PostgreSQL",
        messageFormat: "Column '{0}' of entity '{1}' cannot be created: PostgreSQL keeps that name for a system column; give the member another column with @column(\"…\")",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A parameter or binding starts as the names of the generated code do.</summary>
    public static readonly DiagnosticDescriptor ReservedPrefixName = new(
        id: "ORM117",
        title: "Name reserved for generated code",
        messageFormat: "'{0}' starts with two underscores, which the generated code keeps for its own names; give it another name",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>Two units outside any group have one C# name.</summary>
    public static readonly DiagnosticDescriptor DuplicateUnit = new(
        id: "ORM057",
        title: "Two units of one name",
        messageFormat: "The units '{0}' and '{1}' are both '{2}' in C#; rename one of them",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A parameter or <c>with</c> binding has the name of one declared before it in the unit.</summary>
    public static readonly DiagnosticDescriptor RepeatedUnitName = new(
        id: "ORM130",
        title: "Parameter or binding declared twice",
        messageFormat: "'{0}' is already {1} of this unit; give this one another name",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>Two of the types the build writes in one namespace have one name.</summary>
    public static readonly DiagnosticDescriptor RepeatedTypeName = new(
        id: "ORM131",
        title: "Two generated types of one name",
        messageFormat: "'{0}' is the name of two types of this namespace: {1} and {2}; rename one of them",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>Two entities of a module have names that differ in case alone.</summary>
    public static readonly DiagnosticDescriptor EntitiesDifferingInCase = new(
        id: "ORM131",
        title: "Two generated types of one name",
        messageFormat: "Entities {0} of module '{1}' differ in case alone, and the files generated for them would have one name; rename one of them",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>Two things of a schema that would be generated under one name (048).</summary>
    public static readonly DiagnosticDescriptor OneGeneratedName = new(
        id: "ORM548",
        title: "Two generated names that are one",
        messageFormat: "{0} and {1} are both generated as '{2}'; rename one of them",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>An extension is written without <c>postgres::</c>, or with another database (043).</summary>
    public static readonly DiagnosticDescriptor ExtensionWithoutItsDatabase = new(
        id: "ORM385",
        title: "Extension without its database",
        messageFormat: "{0}: extensions are of PostgreSQL alone; write 'postgres::extension'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A declaration of an extension cannot be read or used (043).</summary>
    public static readonly DiagnosticDescriptor InvalidExtensionDeclaration = new(
        id: "ORM386",
        title: "Invalid extension declaration",
        messageFormat: "Extension '{0}': {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>One extension is declared with two database schemas (043).</summary>
    public static readonly DiagnosticDescriptor ExtensionSchemaDisagreement = new(
        id: "ORM387",
        title: "One extension with two schemas",
        messageFormat: "Extension '{0}' is declared with two schemas: {1}; give one",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM495 — a value of 'GoodbAccessibility' that there is not (060).</summary>
    public static readonly DiagnosticDescriptor UnrecognizedAccessibility = new(
        id: "ORM495",
        title: "Unknown accessibility of the generated types",
        messageFormat: "GoodbAccessibility is neither 'public' nor 'internal'; write one of the two ('public' is the default)",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM564 — a value of 'GoodbDatabases' that there is not (077, 095).</summary>
    public static readonly DiagnosticDescriptor UnrecognizedDatabase = new(
        id: "ORM564",
        title: "Unknown value of GoodbDatabases",
        messageFormat: "GoodbDatabases names a database that there is not; it takes 'PostgreSql', 'Sqlite', or both as 'PostgreSql;Sqlite'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM680 — a project with GoodbQL files that does not say its databases (095).</summary>
    public static readonly DiagnosticDescriptor MissingDatabases = new(
        id: "ORM680",
        title: "Project that does not say its databases",
        messageFormat: "The project has GoodbQL files and does not say the databases that they run on; add <GoodbDatabases>PostgreSql;Sqlite</GoodbDatabases> to a PropertyGroup of the project, or name only the one that it uses",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM681 — <c>GoodbDatabase</c>, the name that the property had (077, 095).</summary>
    public static readonly DiagnosticDescriptor RenamedDatabaseProperty = new(
        id: "ORM681",
        title: "GoodbDatabase is called GoodbDatabases",
        messageFormat: "GoodbDatabase is called GoodbDatabases, and is a list; write <GoodbDatabases>{0}</GoodbDatabases> in its place",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
}
