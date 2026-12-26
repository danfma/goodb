namespace Goodb.SourceGeneration.Emit;

/// <summary>
/// The C# around a value whose GoodbQL type says more than its CLR type: a <c>LocalDateTime</c> is a
/// <c>DateTime</c>, so the generated code tells the provider what it binds and marks what it reads.
/// </summary>
internal static class ValueConversion
{
    internal const string WallClock = "global::Goodb.Abstractions.Mapping.WallClockDateTime";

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
