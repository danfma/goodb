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

/// <summary>What a function of a text is in each database, over operands that are already written.</summary>
/// <param name="PostgreSql">Its SQL in PostgreSQL; the second operand is empty for one that takes a text alone.</param>
/// <param name="Sqlite">Its SQL in SQLite.</param>
internal sealed record TextFunctionSql(
    System.Func<string, string, string> PostgreSql,
    System.Func<string, string, string> Sqlite
);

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
/// hover and the messages ask it which there are, what each takes and what SQL it is.
/// </summary>
internal static class LanguageFunctions
{
    /// <summary>What stands before the <c>.</c> of a call that is always one of the language.</summary>
    public const string Library = "std";

    // What C# trims (char.IsWhiteSpace); PostgreSQL and SQLite trim spaces alone by themselves.
    private const string PostgreSqlWhiteSpace =
        @"E'\t\n\u000b\f\r \u0085\u00a0\u1680\u2000\u2001\u2002\u2003\u2004\u2005\u2006\u2007\u2008\u2009\u200a\u2028\u2029\u202f\u205f\u3000'";

    private const string SqliteWhiteSpace =
        "char(9,10,11,12,13,32,133,160,5760,8192,8193,8194,8195,8196,8197,8198,8199,8200,8201,8202,8232,8233,8239,8287,12288)";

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
            MayBeIndexKey = true,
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
    ];

    private static readonly Dictionary<string, LanguageFunction> ByName = All.ToDictionary(
        x => x.Name,
        System.StringComparer.Ordinal
    );

    // LIKE ignores the case of ASCII letters in SQLite, so texts are searched with what compares their bytes.
    private static readonly Dictionary<TextFunction, TextFunctionSql> Sql = new Dictionary<
        TextFunction,
        TextFunctionSql
    >
    {
        [TextFunction.ToUpper] = Same(text => $"upper({text})"),
        [TextFunction.ToLower] = Same(text => $"lower({text})"),
        [TextFunction.Trim] = new(
            (text, _) => $"btrim({text}, {PostgreSqlWhiteSpace})",
            (text, _) => $"trim({text}, {SqliteWhiteSpace})"
        ),
        [TextFunction.Length] = Same(text => $"length({text})"),
        [TextFunction.ByteLength] = new(
            (bytes, _) => $"octet_length({bytes})",
            (bytes, _) => $"length({bytes})"
        ),
        [TextFunction.Contains] = new(
            (text, sought) => $"(strpos({text}, {sought}) > 0)",
            (text, sought) => $"(instr({text}, {sought}) > 0)"
        ),
        [TextFunction.StartsWith] = new(
            (text, sought) => $"starts_with({text}, {sought})",
            (text, sought) => $"(instr({text}, {sought}) = 1)"
        ),
        // A suffix is a prefix of the text read backwards: 'right' would write the argument twice, which doubles the
        // statement with every level it is nested in. SQLite cannot read a text backwards, so a subquery names the text
        // and the argument, and each is written once. A start before the text takes less than the argument is long, so
        // it never matches.
        [TextFunction.EndsWith] = new(
            (text, sought) => $"starts_with(reverse({text}), reverse({sought}))",
            (text, sought) =>
                "(SELECT substr(\"v\", length(\"v\") - length(\"s\") + 1) = \"s\" FROM (SELECT "
                + $"{text} AS \"v\", {sought} AS \"s\") AS \"__end\")"
        ),
    };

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

    public static LanguageFunction? Find(string name) =>
        ByName.TryGetValue(name, out var function) ? function : null;

    /// <summary>Whether <paramref name="value"/> is the clock and nothing more, parentheses aside.</summary>
    public static bool IsClock(Expression? value) =>
        value?.Unwrapped is FunctionExpression call
        && call.Library == Library
        && call.Name == Now.Name;

    /// <summary>What a function of a text is in each database.</summary>
    public static TextFunctionSql SqlOf(TextFunction function) => Sql[function];

    /// <summary>What an author is told about a function that the language does not have.</summary>
    public static string Unknown(string name) =>
        $"'{Library}.{name}' does not exist; the functions of the language are {Names}";

    /// <summary>All of them, as a message lists them.</summary>
    public static string Names => string.Join(", ", All.Select(x => $"'{x.Name}'"));

    private static TextFunctionSql Same(System.Func<string, string> sql) =>
        new((text, _) => sql(text), (text, _) => sql(text));

    private static LanguageFunction OfText(string name, TextFunction function, string summary) =>
        new(name, [new("text", "String")], GoodbType.String, summary)
        {
            Text = function,
            MayBeIndexKey = true,
        };

    private static LanguageFunction Search(string name, TextFunction function, string summary) =>
        new(name, [new("text", "String"), new("sought", "String")], GoodbType.Bool, summary)
        {
            Text = function,
        };
}
