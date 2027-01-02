using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>A parameter of a function of the language, as a signature shows it.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Type">What it takes, or null where that depends on the other argument.</param>
internal sealed record LanguageParameter(string Name, string? Type)
{
    public string Written => Type is null ? Name : Name + ": " + Type;
}

/// <summary>A function of the language (105).</summary>
/// <param name="Name">Its name, which a module may give a function of its own.</param>
/// <param name="Parameters">What it takes, in order.</param>
/// <param name="Result">The type of what it gives.</param>
/// <param name="Summary">What it does, as an editor says it.</param>
internal sealed record LanguageFunction(
    string Name,
    IReadOnlyList<LanguageParameter> Parameters,
    GoodbType Result,
    string Summary
)
{
    /// <summary>The function of a text that it is, or null.</summary>
    public TextFunction? Text { get; init; }

    /// <summary>Whether an index may have it as a key without a declaration of it.</summary>
    public bool MayBeIndexKey { get; init; }

    /// <summary>Whether a <c>check</c> takes it (124, 126): it gives the same for the same values, always.</summary>
    public bool IsTakenInCheck { get; init; }

    /// <summary>What a duration counts (126), or null for a function that gives a value.</summary>
    public DurationUnit? Duration { get; init; }

    /// <summary>Whether it changes the case of a text, which SQLite does to the letters of ASCII alone.</summary>
    public bool ChangesCase => Text is TextFunction.ToLower or TextFunction.ToUpper;

    /// <summary>
    /// Whether what it gives changes with the rules of the time zones (109), so that no rule of a schema and no default
    /// takes it.
    /// </summary>
    public bool FollowsRulesOfZones { get; init; }

    /// <summary>The name that is always its own, also where the module has a function of the same name.</summary>
    public string Qualified => LanguageFunctions.Library + "." + Name;

    /// <summary>What it takes and gives, as it is shown.</summary>
    public string Signature =>
        $"{Name}({string.Join(", ", Parameters.Select(x => x.Written))}): {Result.Name}";

    /// <summary>
    /// Whether a member of <paramref name="target"/> takes the result when the call alone is assigned to it. A
    /// <c>String</c> takes an instant so, as the text each database writes it.
    /// </summary>
    public bool ConvertsWhenAssignedTo(GoodbType target) =>
        Result.ConvertsTo(target) || (Result == GoodbType.DateTime && target == GoodbType.String);
}

/// <summary>
/// The functions of the language (105). This is the only table of them: the parser, the translators, a completion, a
/// hover and the messages ask it which there are and what each takes. The SQL of one is that of its <see
/// cref="TextFunction"/>, which the renderer of each database writes.
/// </summary>
internal static class LanguageFunctions
{
    /// <summary>What stands before the <c>.</c> of a call that is always one of the language.</summary>
    public const string Library = "std";

    /// <summary>The clock of the database.</summary>
    public static LanguageFunction Now { get; } =
        new(
            "now",
            [],
            GoodbType.DateTime,
            "The clock of the database: the instant at which the statement, or its transaction, started."
        );

    /// <summary>Whether a <c>Map</c> has a key.</summary>
    public static LanguageFunction HasKey { get; } =
        new(
            "has_key",
            [new("map", "Map"), new("key", null)],
            GoodbType.Bool,
            "Whether a Map has the key. What a collection holds is asked with 'in'."
        );

    /// <summary>The characters of a <c>String</c>, or the bytes of a <c>Bytes</c>.</summary>
    public static LanguageFunction Length { get; } =
        new(
            "length",
            [new("value", "String | Bytes")],
            GoodbType.Int,
            "The characters of a String, or the bytes of a Bytes. Missing where the value is."
        )
        {
            Text = TextFunction.Length,
            IsTakenInCheck = true,
            MayBeIndexKey = true,
        };

    /// <summary>The instant at which the clocks of a place show a date and a time (109).</summary>
    public static LanguageFunction InstantOfPlace { get; } =
        new(
            "datetime",
            [new("day", "Date"), new("time", "Time"), new("zone", "String")],
            GoodbType.DateTime,
            "The instant at which the clocks of a time zone show a date and a time. One that they skip, or show twice, is the later of the two instants."
        )
        {
            FollowsRulesOfZones = true,
        };

    public static IReadOnlyList<LanguageFunction> All { get; } =
    [
        OfText(
            "upper",
            TextFunction.ToUpper,
            "The text in upper case. SQLite changes the letters of ASCII alone."
        ),
        OfText(
            "lower",
            TextFunction.ToLower,
            "The text in lower case. SQLite changes the letters of ASCII alone."
        ),
        OfText(
            "trim",
            TextFunction.Trim,
            "The text without the white space at its start and at its end."
        ),
        Length,
        Search(
            "contains",
            TextFunction.Contains,
            "Whether the text has the other one in it, with the same case. For a collection, write 'x in collection'."
        ),
        Search(
            "starts_with",
            TextFunction.StartsWith,
            "Whether the text starts with the other one, with the same case."
        ),
        Search(
            "ends_with",
            TextFunction.EndsWith,
            "Whether the text ends with the other one, with the same case."
        ),
        HasKey,
        Now,
        InstantOfPlace,
        OfDuration("seconds", DurationUnit.Second),
        OfDuration("minutes", DurationUnit.Minute),
        OfDuration("hours", DurationUnit.Hour),
    ];

    /// <summary>The function that took the place of a method, or null; that of <c>Contains</c> depends on the type.</summary>
    public static LanguageFunction? InPlaceOf(string method) =>
        method switch
        {
            "ToUpper" => Find("upper"),
            "ToLower" => Find("lower"),
            "Trim" => Find("trim"),
            "StartsWith" => Find("starts_with"),
            "EndsWith" => Find("ends_with"),
            "ContainsKey" => HasKey,
            "Length" => Length,
            _ => null,
        };

    public static LanguageFunction? Find(string name) => All.FirstOrDefault(x => x.Name == name);

    /// <summary>Whether <paramref name="value"/> is the clock and nothing more, parentheses aside.</summary>
    public static bool IsClock(Expression? value) =>
        value?.Unwrapped is FunctionExpression call
        && call.Library == Library
        && call.Name == Now.Name;

    /// <summary>What an author is told about a function that the language does not have.</summary>
    public static string Unknown(string name) =>
        $"'{Library}.{name}' does not exist; the functions of the language are {Names}";

    /// <summary>All of them, as a message lists them.</summary>
    public static string Names => string.Join(", ", All.Select(x => $"'{x.Name}'"));

    /// <summary>Those that a <c>check</c> takes, as a message lists them.</summary>
    public static string NamesTakenInCheck =>
        string.Join(", ", All.Where(x => x.IsTakenInCheck).Select(x => $"'{x.Name}'"));

    private static LanguageFunction OfDuration(string name, DurationUnit unit) =>
        new(
            name,
            [new("count", "Int | Short")],
            GoodbType.Duration,
            $"A number of {name}, which is added to a DateTime or a LocalDateTime, or taken from one. It is no value by itself."
        )
        {
            Duration = unit,
            IsTakenInCheck = true,
        };

    private static LanguageFunction OfText(string name, TextFunction function, string summary) =>
        new(name, [new("text", "String")], GoodbType.String, summary)
        {
            Text = function,
            IsTakenInCheck = true,
            MayBeIndexKey = true,
        };

    private static LanguageFunction Search(string name, TextFunction function, string summary) =>
        new(name, [new("text", "String"), new("sought", "String")], GoodbType.Bool, summary)
        {
            Text = function,
            IsTakenInCheck = true,
        };
}
