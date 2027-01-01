using System.Globalization;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Diagnostics;

/// <summary>Stable diagnostic descriptors for the GoodbQL generator/analyzer (spec FR-004/FR-028).</summary>
internal static class DiagnosticDescriptors
{
    private const string Category = "GoodbQL";

    /// <summary>A schema/query GoodbQL file could not be parsed.</summary>
    public static readonly DiagnosticDescriptor SyntaxError = new(
        id: "ORM001",
        title: "GoodbQL syntax error",
        messageFormat: "GoodbQL syntax error: {0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A link targets an entity that is not defined in the schema.</summary>
    public static readonly DiagnosticDescriptor UndefinedLinkTarget = new(
        id: "ORM002",
        title: "Link targets an undefined entity",
        messageFormat: "Link '{0}' targets entity '{1}', which is not defined in the schema, and is no value type; the value types are "
            + TypeMap.ValueTypes,
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A property declares a value type that is not a known GoodbQL v1 type.</summary>
    public static readonly DiagnosticDescriptor UnknownPropertyType = new(
        id: "ORM003",
        title: "Unknown property type",
        messageFormat: "Property '{0}' has unknown GoodbQL type '{1}'; the value types are "
            + TypeMap.ValueTypes,
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Use a GoodbQL value type such as String, Char, Byte, Short, Int, Long, Float, Double, Decimal, Bool, Uuid, DateTime, LocalDateTime, Date, Time, Bytes, Json, or JsonText (PascalCase; the old lowercase names were removed)."
    );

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

    // --- 003 LINQ-style grammar diagnostics (FR-009/FR-015) ---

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

    /// <summary>Two members of a generated type have one C# name.</summary>
    public static readonly DiagnosticDescriptor DuplicateMemberName = new(
        id: "ORM028",
        title: "Duplicate member",
        messageFormat: "{0} is declared twice as '{3}' in C#, by '{1}' and '{2}'; {4}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    // --- Feature 012: EdgeQL-style constraints, scalar types, inheritance, annotations ---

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

    /// <summary>A scalar type extends an unknown or non-scalar base (012 FR-007).</summary>
    public static readonly DiagnosticDescriptor UnknownScalarBase = new(
        id: "ORM033",
        title: "Unknown scalar base type",
        messageFormat: "Scalar type '{0}' extends '{1}', which is not a known base scalar type; the value types are "
            + TypeMap.ValueTypes,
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

    /// <summary>A shape nests a collection inside the elements of another collection (018).</summary>
    public static readonly DiagnosticDescriptor NestedShapeCollection = new(
        id: "ORM037",
        title: "Collection inside a collection",
        messageFormat: "Query '{0}' selects the collection '{1}' inside the elements of another collection, which is not supported yet; read it with a query of its own",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A shape selects a collection whose target has no reference back to the owner (018).</summary>
    public static readonly DiagnosticDescriptor CollectionWithoutBacklink = new(
        id: "ORM038",
        title: "Collection without a reference back to its owner",
        messageFormat: "Query '{0}' selects the collection '{1}', but entity '{2}' has no reference to '{3}' to find its elements by",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A shape selects a collection whose target has several references back to the owner (009 R4).</summary>
    public static readonly DiagnosticDescriptor AmbiguousCollectionBacklink = new(
        id: "ORM039",
        title: "Collection with more than one reference back to its owner",
        messageFormat: "Query '{0}' selects the collection '{1}', but entity '{2}' refers to '{3}' more than once ({4}), so say whose elements it holds after its type, as in '(owner: {5})'",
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

    /// <summary>A unit writes <c>@</c> before a name; the prefix belongs to the annotations of the schema.</summary>
    public static readonly DiagnosticDescriptor PrefixedName = new(
        id: "ORM060",
        title: "Name with a prefix",
        messageFormat: "'@{0}' is written '{0}': a parameter or a 'with' binding is used by its name alone",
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

    /// <summary>A parameter or binding name the generated method cannot declare (016 FR-023).</summary>
    public static readonly DiagnosticDescriptor UnusableName = new(
        id: "ORM064",
        title: "Unusable name",
        messageFormat: "'{0}' cannot be used as a name: {1}",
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

    /// <summary>A literal given to a <c>DateTime</c> does not say which instant it is.</summary>
    public static readonly DiagnosticDescriptor NotAnInstant = new(
        id: "ORM046",
        title: "DateTime literal that is not an instant",
        messageFormat: "'{0}' is not an instant, so it cannot be a value of the DateTime '{1}'; write ISO 8601 with its offset, such as \"2024-01-31T13:45:00Z\" or \"2024-01-31T10:45:00-03:00\"",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A literal given to a <c>Decimal</c> is not a number it can hold.</summary>
    public static readonly DiagnosticDescriptor NotADecimal = new(
        id: "ORM047",
        title: "Literal that is not a Decimal",
        messageFormat: "'{0}' is not a number that the Decimal '{1}' can hold",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A <c>DateTime</c> and a <c>LocalDateTime</c> meet in a filter, an assignment or a check.</summary>
    public static readonly DiagnosticDescriptor MixedDateTimeTypes = new(
        id: "ORM048",
        title: "DateTime mixed with LocalDateTime",
        messageFormat: "'{0}' mixes the {1} '{2}' with the {3} '{4}'; a DateTime is an instant and a LocalDateTime is a wall-clock time without a zone",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary><c>now()</c>, an instant, is assigned to a <c>LocalDateTime</c>.</summary>
    public static readonly DiagnosticDescriptor NowIsNotLocal = new(
        id: "ORM049",
        title: "now() assigned to a LocalDateTime",
        messageFormat: "Mutation '{0}' assigns now(), an instant, to the LocalDateTime '{1}'; pass the wall-clock time as a parameter",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A literal given to a <c>LocalDateTime</c> is not a date and time without a zone.</summary>
    public static readonly DiagnosticDescriptor NotALocalDateTime = new(
        id: "ORM050",
        title: "Literal that is not a LocalDateTime",
        messageFormat: "'{0}' is not a date and time without a zone, so it cannot be a value of the LocalDateTime '{1}'; write ISO 8601 without an offset, such as \"2024-01-31T13:45:00\"",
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

    /// <summary>A literal assigned to a member is not a value of the member's type.</summary>
    public static readonly DiagnosticDescriptor LiteralOfAnotherType = new(
        id: "ORM058",
        title: "Value of another type than the member",
        messageFormat: "'{0}' cannot be a value of the {1} '{2}'; {3}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A parameter is assigned to a member of another type.</summary>
    public static readonly DiagnosticDescriptor ParameterOfAnotherType = new(
        id: "ORM058",
        title: "Value of another type than the member",
        messageFormat: "Mutation '{0}' assigns the {1} parameter '{2}' to '{3}', which is {4}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A check compares two members whose types do not compare.</summary>
    public static readonly DiagnosticDescriptor ComparedMembersOfOtherTypes = new(
        id: "ORM058",
        title: "Value of another type than the member",
        messageFormat: "A check of '{0}' compares the {1} '{2}' with the {3} '{4}', and the two types do not compare",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A filter compares a member with a parameter of a type that does not compare with it.</summary>
    public static readonly DiagnosticDescriptor ComparedParameterOfAnotherType = new(
        id: "ORM058",
        title: "Value of another type than the member",
        messageFormat: "'{0}' compares '{1}', which is {2}, with the {3} parameter '{4}', and the two types do not compare",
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

    /// <summary>An insert or update assigns a member twice.</summary>
    public static readonly DiagnosticDescriptor DuplicateAssignment = new(
        id: "ORM028",
        title: "Duplicate member",
        messageFormat: "Mutation '{0}' assigns the member '{1}' more than once",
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

    /// <summary><c>now()</c>, an instant, is assigned to a member that cannot hold one.</summary>
    public static readonly DiagnosticDescriptor NowOfAnotherType = new(
        id: "ORM058",
        title: "Value of another type than the member",
        messageFormat: "Mutation '{0}' assigns now(), an instant, to the {1} '{2}'; pass the value as a parameter",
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

    /// <summary>A constraint has too few or too many arguments, or one of another form than it takes.</summary>
    public static readonly DiagnosticDescriptor ConstraintArgumentsMismatch = new(
        id: "ORM118",
        title: "Wrong arguments of a constraint",
        messageFormat: "Constraint '{0}' {1}",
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

    /// <summary>Two tables or constraints would have one name in the database.</summary>
    public static readonly DiagnosticDescriptor RepeatedRelationName = new(
        id: "ORM032",
        title: "Two things of one name in the database",
        messageFormat: "'{0}' would name both {1} and {2} in the database; name a constraint with 'name:'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>Two foreign keys of a table would have one name, which PostgreSQL refuses.</summary>
    public static readonly DiagnosticDescriptor RepeatedForeignKeyName = new(
        id: "ORM032",
        title: "Two things of one name in the database",
        messageFormat: "'{0}' would name both {1} and {2} in the database, and PostgreSQL takes one foreign key of a name in a table; {3} with '@foreign_key(name: \"…\")'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>Two references would be one foreign key twice, which PostgreSQL refuses.</summary>
    public static readonly DiagnosticDescriptor RepeatedForeignKey = new(
        id: "ORM032",
        title: "Two things of one name in the database",
        messageFormat: "'{0}' would name {1} twice in the database, for '{2}' and for '{3}', and PostgreSQL takes one foreign key of a name in a table; remove one of the two references, or give each its own columns",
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

    /// <summary>A reference or a collection targets an abstract entity, which has no table.</summary>
    public static readonly DiagnosticDescriptor AbstractReferenceTarget = new(
        id: "ORM096",
        title: "Reference to an abstract entity",
        messageFormat: "Reference '{0}' targets '{1}', an abstract entity, which has no table; refer to a concrete entity",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A unit follows a reference to, or a collection of, an entity without a key of one column.</summary>
    public static readonly DiagnosticDescriptor JoinWithoutSingleKey = new(
        id: "ORM098",
        title: "Relationship over an entity without a single-column key",
        messageFormat: "'{0}' reads through '{1}', which needs '{2}' to have a primary key of one column",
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

    /// <summary>A <c>List</c> without <c>order:</c> (030 FR-001).</summary>
    public static readonly DiagnosticDescriptor ListWithoutOrder = new(
        id: "ORM175",
        title: "List without an order",
        messageFormat: "'{0}' is a List, which has an order: write '{0}: List<{1}>(order: {2})', naming members of '{1}', or 'index: member' for a member that keeps the positions; a Set has no order",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A member of <c>order:</c> that cannot order (030 FR-002).</summary>
    public static readonly DiagnosticDescriptor UnorderableMember = new(
        id: "ORM176",
        title: "Member that cannot order a list",
        messageFormat: "'{0}' cannot be ordered by '{1}': {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A <c>Map</c> without <c>key:</c> (030 FR-005).</summary>
    public static readonly DiagnosticDescriptor MapWithoutKey = new(
        id: "ORM177",
        title: "Map without a key",
        messageFormat: "'{0}' is a Map, which has a key: write '{0}: Map<{2}, {1}>(key: member)', naming a required {2} member of '{1}'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>The same of a map of values that an entity holds (047), whose type is not to be changed.</summary>
    public static readonly DiagnosticDescriptor MapOfValuesWithoutKey = new(
        id: "ORM177",
        title: "Map without a key",
        messageFormat: "'{0}' is a Map, which has a key: write 'key: member' beside 'from:' and 'value:', naming a required {2} member of '{1}'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A <c>key:</c> that names a member that cannot be one (030 FR-006).</summary>
    public static readonly DiagnosticDescriptor UnusableKeyMember = new(
        id: "ORM178",
        title: "Member that cannot be the key of a collection",
        messageFormat: "'{0}' cannot be keyed by '{1}': {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A <c>Map</c> whose key is not unique in its owner (030 FR-008).</summary>
    public static readonly DiagnosticDescriptor SharedMapKey = new(
        id: "ORM179",
        title: "Key that two elements can share",
        messageFormat: "Two elements of '{0}' could have the same '{1}': write 'unique({2}, {1})' in 'rules' of 'entity {3}'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A <c>Map</c> of a key type that cannot identify (030 FR-007).</summary>
    public static readonly DiagnosticDescriptor UnusableKeyType = new(
        id: "ORM180",
        title: "Type that cannot be the key of a collection",
        messageFormat: "'{0}' cannot have keys of type '{1}': a key is of a value type that a primary key takes",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A <c>List</c> whose order could not be total (030 FR-003).</summary>
    public static readonly DiagnosticDescriptor ListOfElementWithoutKey = new(
        id: "ORM181",
        title: "List of an element without a primary key",
        messageFormat: "'{0}' cannot be a List: '{1}' has no primary key, which ends the order; declare one, or use a Bag",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>An option that a collection does not take, or a value an option does not take (034 FR-002).</summary>
    public static readonly DiagnosticDescriptor InvalidCollectionOption = new(
        id: "ORM300",
        title: "Invalid option of a collection",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>An <c>owner:</c> that names no reference of the element back to the entity (034 FR-005).</summary>
    public static readonly DiagnosticDescriptor OwnerThatIsNoBacklink = new(
        id: "ORM301",
        title: "Owner that is no reference back",
        messageFormat: "'{0}' cannot be owned through '{1}', which is no reference of '{2}' to '{3}': {4}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A <c>Set</c> whose elements nothing tells apart (034 FR-007).</summary>
    public static readonly DiagnosticDescriptor SetOfElementWithoutKey = new(
        id: "ORM302",
        title: "Set of an element without a key",
        messageFormat: "'{0}' cannot be a Set: '{1}' has no primary key to tell its elements by; name a member of it with 'key:', or declare the collection a Bag",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A shape of a <c>Set</c> that leaves out a member of its key (034 FR-008).</summary>
    public static readonly DiagnosticDescriptor SetShapeWithoutKey = new(
        id: "ORM303",
        title: "Shape of a Set without its key",
        messageFormat: "Query '{0}' selects the Set '{1}' without {2}, of the key of '{3}'; select it, or declare the collection a Bag",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A member that cannot stand alone for the elements of a collection (034 FR-015).</summary>
    public static readonly DiagnosticDescriptor MemberThatCannotStandAlone = new(
        id: "ORM304",
        title: "Member that cannot stand for the elements",
        messageFormat: "Query '{0}' cannot take '{1}' for the elements of '{2}': {3}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A <c>List</c> with both <c>index:</c> and <c>order:</c> (034 FR-018).</summary>
    public static readonly DiagnosticDescriptor ListWithOrderAndIndex = new(
        id: "ORM310",
        title: "List with an index and an order",
        messageFormat: "'{0}' has both 'index:' and 'order:'; a List is ordered by one of them",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A member that cannot keep the position of the elements (034 FR-019).</summary>
    public static readonly DiagnosticDescriptor UnusableIndexMember = new(
        id: "ORM311",
        title: "Member that cannot keep the position",
        messageFormat: "'{0}' cannot keep its positions in '{1}': {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A <c>start:</c> that the member cannot hold, or without <c>index:</c> (034 FR-020).</summary>
    public static readonly DiagnosticDescriptor UnusableStart = new(
        id: "ORM312",
        title: "Invalid start of a list",
        messageFormat: "'{0}' cannot start at {1}: {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A position that an insert could not compute (034 FR-022).</summary>
    public static readonly DiagnosticDescriptor UncomputablePosition = new(
        id: "ORM313",
        title: "Position that no insert could compute",
        messageFormat: "An insert of '{0}' could not tell which '{1}' to write: {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary><c>on conflict</c> over a position that the insert leaves out (034 FR-024).</summary>
    public static readonly DiagnosticDescriptor ConflictOverNextPosition = new(
        id: "ORM314",
        title: "Conflict on a position left out",
        messageFormat: "Mutation '{0}' leaves out '{1}', which is then a position that no element of its owner has, so it cannot be a conflict target; assign it or name another key",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A reference targets an entity whose composite primary key no columns can hold (040).</summary>
    public static readonly DiagnosticDescriptor CompositeKeyReference = new(
        id: "ORM165",
        title: "Reference to a key that cannot be held",
        messageFormat: "Reference '{0}' targets '{1}', whose primary key ({2}) no columns can hold: {3}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A reference targets an entity that has no primary key.</summary>
    public static readonly DiagnosticDescriptor KeylessReference = new(
        id: "ORM166",
        title: "Reference to an entity without a key",
        messageFormat: "Reference '{0}' targets '{1}', which has no primary key for the reference to hold; mark a member of '{1}' with @primary, or declare a value member here instead of the reference",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A composite key that leads back to its own entity (040).</summary>
    public static readonly DiagnosticDescriptor ReferenceToCircularKey = new(
        id: "ORM340",
        title: "Key that leads back to itself",
        messageFormat: "Reference '{0}' targets '{1}', whose primary key leads back to itself, so no columns could hold it",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary><c>@column</c> on a reference that is held by several columns (040).</summary>
    public static readonly DiagnosticDescriptor ColumnOfSeveralColumns = new(
        id: "ORM341",
        title: "One column name for several columns",
        messageFormat: "Reference '{0}' is held by {1} columns, one for each part of the key of '{2}', which @column cannot name; remove it",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>An entity named as the key type of another (040).</summary>
    public static readonly DiagnosticDescriptor NameOfAKeyType = new(
        id: "ORM343",
        title: "Entity named as the key type of another",
        messageFormat: "Entity '{0}' has the name of the type generated for the composite key of '{1}'; rename one of them",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A key that has a shared column that it does not name (040).</summary>
    public static readonly DiagnosticDescriptor UnnamedKeyColumn = new(
        id: "ORM345",
        title: "Column that a key does not name",
        messageFormat: "{0} of '{1}' names '{2}', which brings the column {3} that it does not name: name {4} too, "
            + "or write {5} in place of '{2}' for a key without {3}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true
    );

    /// <summary>Several columns where one value is expected (040).</summary>
    public static readonly DiagnosticDescriptor SeveralColumnsForOneValue = new(
        id: "ORM342",
        title: "Several columns where one value is expected",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A shared part that is no member of the target (040).</summary>
    public static readonly DiagnosticDescriptor UnknownSharedPart = new(
        id: "ORM350",
        title: "Shared part that the target does not have",
        messageFormat: "Reference '{0}' targets '{1}', which has no member '{2}' that a column holds",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A member of the owner that cannot hold a part of what is referred to (040).</summary>
    public static readonly DiagnosticDescriptor UnfitSharedMember = new(
        id: "ORM351",
        title: "Member that cannot hold a shared part",
        messageFormat: "Reference '{0}' cannot take '{2}' of '{1}' from '{3}': {4}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>Parts in <c>by (…)</c> that match neither the primary key nor an unconditional <c>unique</c> (040, 086).</summary>
    public static readonly DiagnosticDescriptor SharedPartWithoutUnique = new(
        id: "ORM352",
        title: "Reference key without a primary or unique constraint",
        messageFormat: "Reference '{0}' refers to '{1}' by a key that is neither its primary key nor an unconditional 'unique'; add {2} to '{1}'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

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
        messageFormat: "{0} of '{1}' over {2} lacks {3}, which its policy compares: a refused insert tells that the value exists where the policy does not reach",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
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

    /// <summary>A text where a <c>Uuid</c> is wanted is not one (033).</summary>
    public static readonly DiagnosticDescriptor UuidLiteralForm = new(
        id: "ORM270",
        title: "Text that is not a Uuid",
        messageFormat: "'{0}' is not a Uuid; write its 32 hexadecimal digits, such as \"0f8fad5b-d9cb-469f-a165-70867728950e\"",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A text where a <c>DateTime</c> is wanted does not say which instant it is (033).</summary>
    public static readonly DiagnosticDescriptor DateTimeLiteralForm = new(
        id: "ORM271",
        title: "Text that is not a DateTime",
        messageFormat: "'{0}' is not an instant, so it is no DateTime; write ISO 8601 with its offset, such as \"2024-01-31T13:45:00Z\" or \"2024-01-31T10:45:00-03:00\"",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A text where a <c>LocalDateTime</c> is wanted is not a date and time without a zone (033).</summary>
    public static readonly DiagnosticDescriptor LocalDateTimeLiteralForm = new(
        id: "ORM272",
        title: "Text that is not a LocalDateTime",
        messageFormat: "'{0}' is not a date and time without a zone, so it is no LocalDateTime; write ISO 8601 without an offset, such as \"2024-01-31T13:45:00\"",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A text where a <c>Date</c> is wanted is not one (033).</summary>
    public static readonly DiagnosticDescriptor DateLiteralForm = new(
        id: "ORM273",
        title: "Text that is not a Date",
        messageFormat: "'{0}' is not a Date; write \"yyyy-MM-dd\", such as \"2024-01-31\"",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A text where a <c>Time</c> is wanted is not one (033).</summary>
    public static readonly DiagnosticDescriptor TimeLiteralForm = new(
        id: "ORM274",
        title: "Text that is not a Time",
        messageFormat: "'{0}' is not a Time; write \"HH:mm\" or \"HH:mm:ss\", with up to seven decimals, such as \"13:45:00.5\"",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A text where a <c>Json</c> or a <c>JsonText</c> is wanted is not a document it takes (033).</summary>
    public static readonly DiagnosticDescriptor JsonLiteralForm = new(
        id: "ORM290",
        title: "Text that is not a JSON document",
        messageFormat: "'{0}' is not a JSON document that the column takes; {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>An alias names what is no type of its module (035).</summary>
    public static readonly DiagnosticDescriptor UnknownAliasedType = new(
        id: "ORM320",
        title: "Alias of a type that does not exist",
        messageFormat: "Alias '{0}' names '{1}', which is no type of the module",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>An alias of itself, directly or through others (035).</summary>
    public static readonly DiagnosticDescriptor AliasCycle = new(
        id: "ORM321",
        title: "Alias of itself",
        messageFormat: "Alias '{0}' names itself: {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A <c>?</c> in an alias (035).</summary>
    public static readonly DiagnosticDescriptor OptionalAlias = new(
        id: "ORM322",
        title: "Optional type in an alias",
        messageFormat: "Alias '{0}' cannot be optional; write '?' where a member is declared",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A declaration of a type with the name of something else (035, 045, #65).</summary>
    public static readonly DiagnosticDescriptor TakenTypeName = new(
        id: "ORM323",
        title: "Name of a type that something else has",
        messageFormat: "The {0} '{1}' has the name of {2}; give it another",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A trait where a type stands (035).</summary>
    public static readonly DiagnosticDescriptor TraitAsType = new(
        id: "ORM324",
        title: "Trait used as a type",
        messageFormat: "{0} '{1}', which is a trait: members that entities reuse with 'extending', with no table and no type",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A type that a collection of values cannot hold (037 FR-003).</summary>
    public static readonly DiagnosticDescriptor UnusableCollectionValueType = new(
        id: "ORM330",
        title: "Type that a collection of values cannot hold",
        messageFormat: "'{0}' cannot be {1} of the collection '{2}'{3}; the types it takes are {4}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A scalar with constraints in a collection of values (037 FR-004).</summary>
    public static readonly DiagnosticDescriptor ConstrainedScalarInCollection = new(
        id: "ORM331",
        title: "Scalar with constraints in a collection of values",
        messageFormat: "'{0}' of the collection '{1}' has constraints, and the items of a collection take none; use its base type, or keep the values as entities of their own, with the constraints on their member",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>An annotation or a constraint that speaks of one value, over a collection of them (037 FR-005).</summary>
    public static readonly DiagnosticDescriptor ConstraintOfOneValue = new(
        id: "ORM332",
        title: "Annotation of one value over a collection",
        messageFormat: "{0} is about one value, and '{1}' is a collection of values",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>An optional element or collection of values (037 FR-006).</summary>
    public static readonly DiagnosticDescriptor MissingValueCollection = new(
        id: "ORM333",
        title: "Collection of values that may be missing",
        messageFormat: "'{0}' is a collection of values, and neither it nor its items may be missing; an empty collection is how it holds none; only a query leaves a list out, declared as 'ids: List<Int>? = null'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>What the options of a collection with a table say wrongly (048).</summary>
    public static readonly DiagnosticDescriptor InvalidCollectionTableOption = new(
        id: "ORM410",
        title: "Invalid option of a collection with a table",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A <c>Bag</c> with <c>table:</c> (048).</summary>
    public static readonly DiagnosticDescriptor BagWithTable = new(
        id: "ORM411",
        title: "Bag with a table",
        messageFormat: "'{0}' is a Bag, which holds equal values, so nothing tells the rows of its table apart; use a List, which has positions, or a Set",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>An entity as the element or the key of a collection with a table (048).</summary>
    public static readonly DiagnosticDescriptor EntityInCollectionTable = new(
        id: "ORM412",
        title: "Entity in a collection with a table",
        messageFormat: "'{0}' is an entity, and a collection with a table of its own holds values or a record; many-to-many is not there yet",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>What a <c>record</c> cannot declare (048).</summary>
    public static readonly DiagnosticDescriptor InvalidRecord = new(
        id: "ORM413",
        title: "Invalid record",
        messageFormat: "{0}",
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

    /// <summary>A <c>record</c> where none can be used (048).</summary>
    public static readonly DiagnosticDescriptor MisusedRecord = new(
        id: "ORM414",
        title: "Record outside a collection with a table",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>An owner of a collection with a table without a primary key (048).</summary>
    public static readonly DiagnosticDescriptor CollectionTableOwnerWithoutKey = new(
        id: "ORM415",
        title: "Collection with a table in an entity without a key",
        messageFormat: "'{0}' has a table of its own, whose rows are of one '{1}', which has no primary key",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>Two members of the table of a collection with one name (048).</summary>
    public static readonly DiagnosticDescriptor RepeatedCollectionTableMember = new(
        id: "ORM416",
        title: "Two members of a collection's table with one name",
        messageFormat: "The rows of '{0}', a collection of '{1}', would have two members named '{2}': the reference to the owner is named after it, beside the key, the position, the value or the members of the record. Rename the entity or the member of the record",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A member that goes between a column and a table of its own, which <c>create</c> does not write (048).</summary>
    public static readonly DiagnosticDescriptor CollectionMovesData = new(
        id: "ORM418",
        title: "Collection between a column and a table",
        messageFormat: "'{0}' goes between a column and a table of its own, which moves its values. Write it by hand, in a "
            + "migration of 'goodb migration create --empty': add the member under another name, copy the values with "
            + "'sql', drop the old member and rename the new one.",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary><c>struct</c>, which is called <c>record</c> (055).</summary>
    public static readonly DiagnosticDescriptor StructIsRecord = new(
        id: "ORM440",
        title: "'struct' is called 'record'",
        messageFormat: "'struct' is not a word of GoodbQL; write 'record'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A record where it cannot be (055).</summary>
    public static readonly DiagnosticDescriptor MisplacedRecord = new(
        id: "ORM441",
        title: "Record where it cannot be",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary><c>from … in</c> over something that is no parameter of a list of records (055).</summary>
    public static readonly DiagnosticDescriptor NoListOfRecords = new(
        id: "ORM442",
        title: "Rows from something that is no list of records",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>An insert from a list that cannot be (055).</summary>
    public static readonly DiagnosticDescriptor UnsupportedListInsert = new(
        id: "ORM443",
        title: "Insert from a list that cannot be",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A member that a record has not (055).</summary>
    public static readonly DiagnosticDescriptor UnknownRecordMember = new(
        id: "ORM444",
        title: "Unknown member of a record",
        messageFormat: "Record '{0}' has no member '{1}'{2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A member of an item that <c>else update</c> cannot read (055, 083).</summary>
    public static readonly DiagnosticDescriptor UnreadRowMember = new(
        id: "ORM445",
        title: "Member of an item that the conflict cannot read",
        messageFormat: "'{0}.{1}' is read by 'else update' only where the insert assigns it as it is to a column of its type, and a reference that shares members of the row is not",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A declaration of a function that cannot be used (042).</summary>
    public static readonly DiagnosticDescriptor InvalidFunctionDeclaration = new(
        id: "ORM370",
        title: "Invalid function declaration",
        messageFormat: "Function '{0}': {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A name that a function cannot have (042).</summary>
    public static readonly DiagnosticDescriptor FunctionNameTaken = new(
        id: "ORM371",
        title: "Function name taken",
        messageFormat: "'{0}' cannot be the name of a function: {1}",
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

    /// <summary>A query without from that uses a form that belongs to rows (042, 056).</summary>
    public static readonly DiagnosticDescriptor SelectWithoutFrom = new(
        id: "ORM375",
        title: "Query without from",
        messageFormat: "Query '{0}' has no 'from': {1}",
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

    /// <summary>ORM390 — <c>@column_type</c> without a database (044).</summary>
    public static readonly DiagnosticDescriptor ColumnTypeWithoutDatabase = new(
        id: "ORM390",
        title: "Column type without a database",
        messageFormat: "'@column_type' is a type of one database; write '@postgres::column_type(\"{0}\")'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>An item of a map where none is read, or read wrongly (047).</summary>
    public static readonly DiagnosticDescriptor InvalidItemRead = new(
        id: "ORM405",
        title: "Item of a map that cannot be read",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM425 — a written value that <c>@one_of</c> does not list, stored or compared with.</summary>
    public static readonly DiagnosticDescriptor ValueNotListed = new(
        id: "ORM425",
        title: "Value that '@one_of' does not list",
        messageFormat: "{0} is not among the values that '@one_of' lists for '{1}': {2}{3}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM391 — <c>@sqlite::column_type</c> (044).</summary>
    public static readonly DiagnosticDescriptor SqliteColumnType = new(
        id: "ORM391",
        title: "Column type of SQLite",
        messageFormat: "'@sqlite::column_type' is not supported: SQLite has no type that a value is converted to; remove it, and write '@postgres::column_type' for PostgreSQL",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>What says that the values of a collection are read from an entity, written wrong (047 FR-012).</summary>
    public static readonly DiagnosticDescriptor InvalidReadOfValues = new(
        id: "ORM406",
        title: "Invalid 'from:' or 'value:' of a collection",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM392 — the text of a column type is not the name of a type (044).</summary>
    public static readonly DiagnosticDescriptor InvalidColumnType = new(
        id: "ORM392",
        title: "Invalid column type",
        messageFormat: "'{0}' is not the name of a type; write 'name' or 'schema.name', either followed by '(n)' or '(n, m)'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A <c>value:</c> that names no member that can be a value of the collection (047 FR-012).</summary>
    public static readonly DiagnosticDescriptor UnusableValueMember = new(
        id: "ORM407",
        title: "Unusable value member of a collection",
        messageFormat: "'value:' of the collection '{0}' cannot be '{1}': {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM393 — a column type that cannot keep the values of the member (044).</summary>
    public static readonly DiagnosticDescriptor UnusableColumnType = new(
        id: "ORM393",
        title: "Column type that does not fit",
        messageFormat: "{0} cannot be kept in a column of type '{1}': {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM568 — a size that is no size of a <c>String</c> or a <c>Decimal</c> (079).</summary>
    public static readonly DiagnosticDescriptor InvalidTypeSize = new(
        id: "ORM568",
        title: "Size that is not one",
        messageFormat: "{0} has a size that is not one: {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM569 — a size where none is taken (079).</summary>
    public static readonly DiagnosticDescriptor MisplacedTypeSize = new(
        id: "ORM569",
        title: "Size where none is taken",
        messageFormat: "{0} takes no size: {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM570 — a rule or a value that the size makes useless or impossible (079).</summary>
    public static readonly DiagnosticDescriptor RuleAgainstTypeSize = new(
        id: "ORM570",
        title: "Rule that the size makes useless or impossible",
        messageFormat: "'{0}' of member '{1}' {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A write to a collection that only reads (047 FR-016).</summary>
    public static readonly DiagnosticDescriptor WriteOfReadValues = new(
        id: "ORM408",
        title: "Write to values that are read from an entity",
        messageFormat: "'{0}' is read from the entity '{1}', and is not written here; write to '{1}' instead",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM394 — two column types for one column (044).</summary>
    public static readonly DiagnosticDescriptor ConflictingColumnTypes = new(
        id: "ORM394",
        title: "Two column types for one column",
        messageFormat: "{0} has the column types '{1}' and '{2}'; a column has one",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A shape of a collection of values (047 FR-015).</summary>
    public static readonly DiagnosticDescriptor ShapeOfValues = new(
        id: "ORM409",
        title: "Shape of a collection of values",
        messageFormat: "'{0}' is a collection of values, which have no members; select it as '{0}', without a shape",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A name of <c>@csharp</c> that C# has no such name for (045).</summary>
    public static readonly DiagnosticDescriptor InvalidCSharpName = new(
        id: "ORM395",
        title: "Invalid C# name",
        messageFormat: "'{0}' is no C# name of a type; write it with its namespace, as 'Domain.Email', without 'global::', type arguments or '?'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A collection of values of a scalar with <c>@csharp</c> (045).</summary>
    public static readonly DiagnosticDescriptor CSharpTypeInCollection = new(
        id: "ORM396",
        title: "Type of the user in a collection of values",
        messageFormat: "'{0}' has a C# type of its own ('@csharp'), which a collection of values does not hold yet: write '{1}' there, or make the elements an entity",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>Two files of a module that declare one scalar with different C# types (045).</summary>
    public static readonly DiagnosticDescriptor CSharpTypeDisagreement = new(
        id: "ORM397",
        title: "One scalar with two C# types",
        messageFormat: "Scalar '{0}' is declared with another base, C# type or converter in another file of its module; give one",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM660 — files of one module that declare one scalar with different bases (131).</summary>
    public static readonly DiagnosticDescriptor ScalarBaseDisagreement = new(
        id: "ORM660",
        title: "One scalar with two bases",
        messageFormat: "Scalar '{0}' is declared with different bases, {1}; give every declaration of it the same base",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A parameter of a scalar with <c>@csharp</c> after <c>skip</c> or <c>take</c> (045).</summary>
    public static readonly DiagnosticDescriptor CSharpTypeAsRowCount = new(
        id: "ORM398",
        title: "Type of the user as a number of rows",
        messageFormat: "'{0}' takes a number of rows, and '{1}' has a C# type of its own ('@csharp'); declare it as '{2}'",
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

    /// <summary>ORM493 — a name after 'of' that cannot be locked (059).</summary>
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

    /// <summary>ORM508 — a member that cannot be in an index (063).</summary>
    public static readonly DiagnosticDescriptor UnindexableMember = new(
        id: "ORM508",
        title: "A member that cannot be in an index",
        messageFormat: "'{0}' cannot be in an index of '{1}': {2}",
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

    /// <summary>ORM509 — a condition that no index can have (063).</summary>
    public static readonly DiagnosticDescriptor InvalidIndexCondition = new(
        id: "ORM509",
        title: "A condition that no index can have",
        messageFormat: "The index of '{0}' cannot have this condition: {1}",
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

    /// <summary>ORM510 — an option that an index cannot take, or that changes nothing (063, 101).</summary>
    public static readonly DiagnosticDescriptor InvalidIndexOption = new(
        id: "ORM510",
        title: "An access method, include, nulls or database that an index cannot take",
        messageFormat: "{0}",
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

    /// <summary>ORM511 — condition of no partial unique index (063).</summary>
    public static readonly DiagnosticDescriptor ConflictConditionOfNoIndex = new(
        id: "ORM511",
        title: "Condition of no partial unique index",
        messageFormat: "Mutation '{0}': no partial unique index of '{1}' over ({2}) has this 'where'{3}",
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

    /// <summary>ORM530 — A text of a schema or of a migration has a carriage return, which Git may change.</summary>
    public static readonly DiagnosticDescriptor CarriageReturnInText = new(
        id: "ORM530",
        title: "Carriage return in a text",
        messageFormat: "This text has a carriage return written in the file, which Git may change when it checks the file out, and the text with it. Add '*{0} text eol=lf' to .gitattributes",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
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

    // ORM553 retired — single-part entity keys are valid parameter types (086). Do not reuse.

    // ORM513 retired — do not reuse.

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

    /// <summary>ORM514 — a condition on a conflict target that is a constraint (063, 083).</summary>
    public static readonly DiagnosticDescriptor ConditionOnAKey = new(
        id: "ORM514",
        title: "A condition on a conflict target that is a constraint",
        messageFormat: "Mutation '{0}': 'matched by {1}' is a key of '{2}', which is no partial index and takes no 'where'",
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

    /// <summary>ORM584 — <c>stream</c> before a query without <c>from</c> or before a <c>mutation</c> (081).</summary>
    public static readonly DiagnosticDescriptor InvalidStreamModifier = new(
        id: "ORM584",
        title: "Invalid 'stream' modifier",
        messageFormat: "'stream' is only valid before a query with 'from'; {0}",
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

    /// <summary>ORM595 — invalid <c>@when_deleted</c> argument or target (084).</summary>
    public static readonly DiagnosticDescriptor InvalidWhenDeleted = new(
        id: "ORM595",
        title: "Invalid '@when_deleted' rule",
        messageFormat: "'@when_deleted' on '{0}': {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM596 — <c>@when_deleted(null)</c> on a required reference or a primary key column (084).</summary>
    public static readonly DiagnosticDescriptor InvalidWhenDeletedNull = new(
        id: "ORM596",
        title: "'@when_deleted(null)' cannot null this reference",
        messageFormat: "'@when_deleted(null)' on '{0}.{1}': {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM597 — <c>@when_deleted(null)</c> on a reference with shared parts without <c>GoodbDatabases=PostgreSql</c> (077, 084).</summary>
    public static readonly DiagnosticDescriptor SharedWhenDeletedNullOnSqlite = new(
        id: "ORM597",
        title: "'@when_deleted(null)' with shared columns requires PostgreSQL alone",
        messageFormat: "'@when_deleted(null)' on '{0}.{1}', which shares columns with '{0}', emits 'ON DELETE SET NULL ({2})' on PostgreSQL 15+ and has no form on SQLite; set <GoodbDatabases>PostgreSql</GoodbDatabases> if the project runs on PostgreSQL alone",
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

    /// <summary>ORM614 — a schema <c>function</c> declared with an aggregate function name (087).</summary>
    public static readonly DiagnosticDescriptor FunctionNamedAsAggregate = new(
        id: "ORM614",
        title: "Function has the name of an aggregate",
        messageFormat: "'{0}' cannot be the name of a function: it is an aggregate function of the language",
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

    /// <summary>ORM625 — <c>@foreign_key</c> on a reference without a name that a foreign key may have, or with more than it.</summary>
    public static readonly DiagnosticDescriptor InvalidForeignKeyName = new(
        id: "ORM625",
        title: "Invalid name of a foreign key",
        messageFormat: "'@foreign_key' on '{0}': {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM626 — <c>@foreign_key</c> on what is no reference to one entity.</summary>
    public static readonly DiagnosticDescriptor MisplacedForeignKeyName = new(
        id: "ORM626",
        title: "Name of a foreign key where there is none",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM627 — <c>@foreign_key</c> on a reference of an <c>external entity</c>.</summary>
    public static readonly DiagnosticDescriptor ForeignKeyNameOfExternalEntity = new(
        id: "ORM627",
        title: "Name of a foreign key of an external entity",
        messageFormat: "'@foreign_key' on '{0}.{1}': the external entity '{0}' has no foreign key that Goodb creates or changes; leave the annotation out",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM628 — invalid <c>by (…)</c> key clause on a reference or non-reference member (086).</summary>
    public static readonly DiagnosticDescriptor InvalidReferenceKeyClause = new(
        id: "ORM628",
        title: "Invalid 'by' key clause",
        messageFormat: "Reference '{0}' to '{1}': {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM629 — target member named in <c>by (…)</c> cannot be part of a referenced key (086).</summary>
    public static readonly DiagnosticDescriptor UnusableReferenceKeyPart = new(
        id: "ORM629",
        title: "Member cannot be part of a referenced key",
        messageFormat: "Reference '{0}' targets '{1}', whose member '{2}' cannot be part of a referenced key: {3}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM630 — optionality mismatch on a reference whose every part is shared (086).</summary>
    public static readonly DiagnosticDescriptor AllSharedReferenceOptionality = new(
        id: "ORM630",
        title: "All-shared reference optionality mismatch",
        messageFormat: "Reference '{0}' to '{1}': {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM631 — <c>@column</c> on a reference whose every part is shared and owns no column (086).</summary>
    public static readonly DiagnosticDescriptor ColumnOnAllSharedReference = new(
        id: "ORM631",
        title: "'@column' on a reference with no column of its own",
        messageFormat: "Reference '{0}' shares every part of its key and has no column of its own for '@column' to name",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM632 — generated key type name (<c>&lt;Entity&gt;Key</c> or <c>&lt;Entity&gt;By&lt;Parts&gt;</c>) collides with another type or member (086).</summary>
    public static readonly DiagnosticDescriptor KeyTypeNameCollision = new(
        id: "ORM632",
        title: "Generated key type name collides",
        messageFormat: "Key type '{0}' generated for '{1}' collides with {2}; rename one of them",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM633 — invalid <c>by (…)</c> key clause on a parameter or record, or keyless entity parameter without <c>by (…)</c> (086).</summary>
    public static readonly DiagnosticDescriptor InvalidKeyParameterClause = new(
        id: "ORM633",
        title: "Invalid key clause on a parameter or record",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM634 — reference or key compared directly with a plain value instead of naming a key part or passing a key (086).</summary>
    public static readonly DiagnosticDescriptor ReferenceComparedWithPlainValue = new(
        id: "ORM634",
        title: "Reference compared directly with a plain value",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM635 — comparison or assignment between incompatible key types, or plain value assigned directly to a reference (086).</summary>
    public static readonly DiagnosticDescriptor IncompatibleKeyTypes = new(
        id: "ORM635",
        title: "Incompatible key types",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM636 — invalid assignment to an all-shared reference, shared reference part, incomplete parts, or mixed whole and part assignment (086).</summary>
    public static readonly DiagnosticDescriptor InvalidReferencePartAssignment = new(
        id: "ORM636",
        title: "Invalid reference or reference-part assignment",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM637 — <c>insert</c> <c>with</c> binding (primary key) assigned to a reference by an alternate key (086).</summary>
    public static readonly DiagnosticDescriptor InsertBindingKeyMismatch = new(
        id: "ORM637",
        title: "Insert binding holds primary key, not alternate key",
        messageFormat: "Binding '{0}' holds the primary key of '{1}' ('{2}'), which cannot be assigned to '{3}' ('{4}'); add 'returning' to the insert and assign by parts",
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

    /// <summary>ORM645 — a constraint declared by the applied migrations is missing from the database, or is there as a deferrable one.</summary>
    public static readonly DiagnosticDescriptor ConstraintLacking = new(
        id: "ORM645",
        title: "Constraint that the database lacks",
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

    /// <summary>ORM667 — <c>pick n per key</c> without an <c>order by</c> before it (094).</summary>
    public static readonly DiagnosticDescriptor UnorderedPick = new(
        id: "ORM667",
        title: "'pick' without an order",
        messageFormat: "Query '{0}' picks rows of each key without an 'order by' before 'pick', so which ones it keeps is not deterministic; write 'order by …' before it",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM668 — <c>value as Type</c> between two types that no cast goes between (092).</summary>
    public static readonly DiagnosticDescriptor CastNotAllowed = new(
        id: "ORM668",
        title: "No cast between the two types",
        messageFormat: "'as {0}' does not take a value of type '{1}': {2}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM669 — <c>value as Type</c> where the value is of that type already (092).</summary>
    public static readonly DiagnosticDescriptor CastToOwnType = new(
        id: "ORM669",
        title: "Cast to the type that the value has",
        messageFormat: "The value is of type '{0}' already; remove 'as {1}'",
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

    /// <summary>ORM670 — reading a key of a <c>Json</c> value without <c>as &lt;Type&gt;</c> (089).</summary>
    public static readonly DiagnosticDescriptor JsonValueTypeRequired = new(
        id: "ORM670",
        title: "JSON value requires 'as <Type>'",
        messageFormat: "Reading a value inside a 'Json' requires 'as <Type>', such as 'as String' or 'as Decimal'",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM671 — unsupported target type in <c>as &lt;Type&gt;</c> when reading a <c>Json</c> value (089).</summary>
    public static readonly DiagnosticDescriptor JsonValueUnsupportedType = new(
        id: "ORM671",
        title: "Type not supported when reading a JSON value",
        messageFormat: "A 'Json' value cannot be read as '{0}'; supported types are String, Bool, Byte, Short, Int, Long, Float, Double and Decimal",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM672 — non-text-literal key when reading a <c>Json</c> value (089).</summary>
    public static readonly DiagnosticDescriptor JsonValueKeyNotTextLiteral = new(
        id: "ORM672",
        title: "JSON key must be a text literal",
        messageFormat: "A 'Json' key must be a text literal, such as '[\"name\"]'; array positions and dynamic keys are not supported in this version",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM673 — reading a key from a <c>JsonText</c> value (089).</summary>
    public static readonly DiagnosticDescriptor JsonTextNotReadableByKey = new(
        id: "ORM673",
        title: "'JsonText' cannot be read by key",
        messageFormat: "Cannot read a value by key from 'JsonText'; use 'Json' instead",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>
    /// ORM674 — reading a <c>Json</c> value (089), or any other <c>as</c> (092), in a check, policy, index, default or
    /// migration.
    /// </summary>
    public static readonly DiagnosticDescriptor JsonValueNotAllowedHere = new(
        id: "ORM674",
        title: "'as' is not allowed here",
        messageFormat: "{0} is not allowed in {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>
    /// ORM675 — <c>as &lt;Type&gt;</c> applied to what is not one value: a whole <c>Json</c>, a collection (089, 092).
    /// </summary>
    public static readonly DiagnosticDescriptor JsonValueSourceNotJson = new(
        id: "ORM675",
        title: "'as' takes one value",
        messageFormat: "{0}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM676 — writing a key inside a <c>Json</c> document (089).</summary>
    public static readonly DiagnosticDescriptor JsonValueWriteNotSupported = new(
        id: "ORM676",
        title: "Writing inside a 'Json' document is not supported",
        messageFormat: "Writing a key inside a 'Json' document is not supported in this version; assign the whole '{0}' member instead",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>The literal of an <c>in zone</c> is no time zone (093).</summary>
    public static readonly DiagnosticDescriptor UnknownTimeZone = new(
        id: "ORM677",
        title: "Unknown time zone",
        messageFormat: "'{0}' is not the name of a time zone; write a name of IANA, such as \"America/Sao_Paulo\" or \"UTC\", and neither an abbreviation nor an offset",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>A day, a time or a part of them is read of a <c>DateTime</c> (093).</summary>
    public static readonly DiagnosticDescriptor InstantWithoutZone = new(
        id: "ORM678",
        title: "Member of a DateTime without a time zone",
        messageFormat: "A DateTime is an instant, so it has no '{0}' until a time zone is given; write '(… in zone \"America/Sao_Paulo\").{0}', with the zone that is meant",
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

    /// <summary>ORM692 — an argument of the call of an index that is neither a member nor a literal (101).</summary>
    public static readonly DiagnosticDescriptor IndexCallArgument = new(
        id: "ORM692",
        title: "Argument of the call of an index that is no member and no literal",
        messageFormat: "an index calls '{0}' with members of the entity and with literals alone, as in 'lower(email)': no expression, no other call, no session value and no part of a reference",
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

    /// <summary>ORM697 — a <c>refresh</c> of what keeps no rows, or one that the database would refuse (099).</summary>
    public static readonly DiagnosticDescriptor InvalidRefresh = new(
        id: "ORM697",
        title: "Invalid refresh",
        messageFormat: "{0}",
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
        messageFormat: "Function '{0}' calls itself: {1}; its body is written where it is called, which would never end",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM702 — the body of a function is not of the type that is declared (103).</summary>
    public static readonly DiagnosticDescriptor FunctionResultMismatch = new(
        id: "ORM702",
        title: "Function body of another type than its result",
        messageFormat: "Function '{0}' is declared to give {1}, and its body gives {2}; {3}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <summary>ORM703 — a value that may change is read twice and cannot be computed once (103).</summary>
    public static readonly DiagnosticDescriptor ArgumentNotHeld = new(
        id: "ORM703",
        title: "Argument that would be computed more than once",
        messageFormat: "'{0}' reads '{1}' more than once, and this value may be another one each time it is computed; it cannot be computed once {2}",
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

/// <summary>An equatable, pipeline-safe description of a diagnostic (research §5).</summary>
/// <param name="Descriptor">The descriptor to report.</param>
/// <param name="Location">The source location, or <see langword="null"/> for a file-less diagnostic.</param>
/// <param name="MessageArgs">Message format arguments.</param>
internal sealed record DiagnosticInfo(
    DiagnosticDescriptor Descriptor,
    LocationInfo? Location,
    EquatableArray<string> MessageArgs
)
{
    /// <summary>
    /// Whether it is said of a limit that PostgreSQL alone has, by a parser, which does not know the databases of the
    /// project. What was read holds all the same where PostgreSQL never runs (095).
    /// </summary>
    public bool IsLimitOfPostgreSql { get; init; }

    /// <summary>Whether a <c>when</c> after the clause would take it away, so that it may follow from an unfinished one (100).</summary>
    public bool MayWaitForWhen { get; init; }

    /// <summary>What is added to the message where the text was read, such as how SQL is said to be SQL (061).</summary>
    public string? Note { get; init; }

    /// <summary>
    /// Marks a diagnostic wrapped in another code (such as <c>ORM239</c> for a migration data statement) as coming
    /// from a syntax form removed by a newer version (086).
    /// </summary>
    public bool MarksRemovedMigrationForm { get; init; }

    /// <summary>
    /// Whether this diagnostic reports a syntax form removed by a newer version (<c>ORM105</c>, <c>ORM655</c>,
    /// <c>ORM656</c>, or a migration data statement wrapped as <c>ORM239</c>), so the migration CLI can print upgrade
    /// instructions (086, 090).
    /// </summary>
    public bool IsRemovedMigrationForm =>
        MarksRemovedMigrationForm
        || Descriptor == DiagnosticDescriptors.RemovedDeclarationSyntax
        || Descriptor == DiagnosticDescriptors.MissingItemSeparator
        || Descriptor == DiagnosticDescriptors.CommaBetweenItems;

    /// <summary>
    /// Whether a project of these databases is told it: neither a limit of PostgreSQL where SQLite runs alone (095), nor
    /// a warning about SQLite where PostgreSQL does (077).
    /// </summary>
    public bool IsToldFor(TargetDatabase database) =>
        !(IsLimitOfPostgreSql && database.IsSqliteAlone())
        && !(IsWarningOfSqlite && database.IsPostgreSqlAlone());

    private bool IsWarningOfSqlite => Descriptor == DiagnosticDescriptors.AsciiOnlyCase;

    public bool IsError => Descriptor.DefaultSeverity == DiagnosticSeverity.Error;

    /// <summary>
    /// Whether it is an error other than a <c>todo</c> that is left, which is work to do in a file that may be read and
    /// written all the same.
    /// </summary>
    public bool IsErrorBesidesTodo =>
        IsError && Descriptor != DiagnosticDescriptors.UndecidedChange;

    /// <summary>The message of the descriptor with its arguments.</summary>
    public string Message
    {
        get
        {
            var said = string.Format(
                CultureInfo.InvariantCulture,
                Descriptor.MessageFormat,
                MessageArgs.Cast<object>().ToArray()
            );

            return Note is null ? said : $"{said}. {Note}";
        }
    }
}

/// <summary>An equatable, pipeline-safe source location over a GoodbQL file (research §5).</summary>
/// <param name="FilePath">The GoodbQL file path.</param>
/// <param name="TextSpan">The character span.</param>
/// <param name="LineSpan">The line/column span (zero-based).</param>
internal sealed record LocationInfo(string FilePath, TextSpan TextSpan, LinePositionSpan LineSpan);
