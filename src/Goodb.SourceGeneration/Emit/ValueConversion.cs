using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Emit;

/// <summary>
/// The C# around a value whose GoodbQL type says more than its CLR type: a <c>LocalDateTime</c> is a
/// <c>DateTime</c>, so the generated code tells the provider what it binds and marks what it reads.
/// </summary>
internal static class ValueConversion
{
    internal const string WallClock = "global::Goodb.Abstractions.Mapping.WallClockDateTime";

    /// <summary>What refuses a null in a list of a type of the user, for which no converter is asked.</summary>
    internal const string RefusedNull =
        "throw new global::System.ArgumentException(\"Goodb: a list holds no null.\")";

    /// <summary>
    /// The expression that binds a value of a type of the user (045): what its converter makes of it, and NULL, which the
    /// converter is not given, where it may hold no value.
    /// </summary>
    public static string Bind(string dslType, string value, ConvertedValue converted)
    {
        var type = converted.Type;

        if (!converted.MayBeNull)
        {
            return Bind(dslType, ToDatabase(type, value));
        }

        var database = dslType == "LocalDateTime" ? WallClock : type.DatabaseTypeName;
        var present = Bind(dslType, ToDatabase(type, "__present"));

        // One operand, whatever the caller writes around it.
        return $"({value} switch {{ {{ }} __present => {present}, _ => ({database}?)null }})";
    }

    /// <summary>
    /// The values of a list of a type of the user, as its converter makes them. A list of one holds no null.
    /// </summary>
    public static string BindList(string dslType, string values, CSharpType type) =>
        Bind(dslType, ListToDatabase(values, type));

    /// <summary>The array of what the converter makes of each of <paramref name="values"/>.</summary>
    public static string ListToDatabase(string values, CSharpType type) =>
        "global::System.Linq.Enumerable.ToArray(global::System.Linq.Enumerable.Select("
        + $"{values}, static __element => __element is {{ }} __present ? {ToDatabase(type, "__present")} "
        + $": {RefusedNull}))";

    /// <summary>The expression of what the converter makes of <paramref name="value"/>, which is there.</summary>
    public static string ToDatabase(CSharpType type, string value) =>
        $"{type.ConverterName}.ToDatabase({value})";

    /// <summary>The expression for the value of a type of the user that <paramref name="read"/> gives (045).</summary>
    public static string FromDatabase(CSharpType type, string read) =>
        $"{type.ConverterName}.FromDatabase({read})";

    /// <summary>The expression that binds <paramref name="value"/> as a parameter.</summary>
    public static string Bind(string dslType, string value) =>
        dslType == "LocalDateTime" ? $"{WallClock}.From({value})" : value;

    /// <summary>
    /// The expression that refuses a <paramref name="value"/> of the wrong kind, or null when the type takes any.
    /// </summary>
    public static string? Guard(string dslType, string value) =>
        dslType switch
        {
            "DateTime" => $"global::Goodb.Abstractions.Mapping.UtcInstant.From({value})",
            "LocalDateTime" => Bind(dslType, value),
            _ => null,
        };

    /// <summary>The expression for the value that <paramref name="read"/> takes from the database.</summary>
    public static string Read(string dslType, string read, bool isNullable = false) =>
        dslType != "LocalDateTime" ? read
        : isNullable ? $"(global::System.DateTime?){WallClock}.FromStored({read})"
        : $"(global::System.DateTime){WallClock}.FromStored({read})";
}
