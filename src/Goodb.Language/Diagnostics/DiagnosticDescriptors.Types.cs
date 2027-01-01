using Goodb.SourceGeneration.Emit;

namespace Goodb.SourceGeneration.Diagnostics;

internal static partial class DiagnosticDescriptors
{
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

    /// <summary><c>now()</c>, an instant, is assigned to a member that cannot hold one.</summary>
    public static readonly DiagnosticDescriptor NowOfAnotherType = new(
        id: "ORM058",
        title: "Value of another type than the member",
        messageFormat: "Mutation '{0}' assigns now(), an instant, to the {1} '{2}'; pass the value as a parameter",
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

    /// <summary>ORM390 — <c>@column_type</c> without a database (044).</summary>
    public static readonly DiagnosticDescriptor ColumnTypeWithoutDatabase = new(
        id: "ORM390",
        title: "Column type without a database",
        messageFormat: "'@column_type' is a type of one database; write '@postgres::column_type(\"{0}\")'",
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

    /// <summary>ORM392 — the text of a column type is not the name of a type (044).</summary>
    public static readonly DiagnosticDescriptor InvalidColumnType = new(
        id: "ORM392",
        title: "Invalid column type",
        messageFormat: "'{0}' is not the name of a type; write 'name' or 'schema.name', either followed by '(n)' or '(n, m)'",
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

    /// <summary>ORM394 — two column types for one column (044).</summary>
    public static readonly DiagnosticDescriptor ConflictingColumnTypes = new(
        id: "ORM394",
        title: "Two column types for one column",
        messageFormat: "{0} has the column types '{1}' and '{2}'; a column has one",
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
}
