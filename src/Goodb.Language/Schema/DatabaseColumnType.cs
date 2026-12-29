using System.Globalization;
using System.Text.RegularExpressions;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// The PostgreSQL type that <c>@postgres::column_type</c> gives a column (044): <c>name</c> or <c>schema.name</c>, either
/// followed by <c>(n)</c> or <c>(n,m)</c>. It is identifiers and digits and nothing else, so it can be written into SQL
/// as it is, unquoted, which is how <c>varchar</c> and <c>char</c> keep their meaning.
/// </summary>
internal readonly record struct DatabaseColumnType
{
    private static readonly Regex Grammar = new(
        @"\A(?<name>[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)?)"
            + @"(\s*\(\s*(?<first>[0-9]+)\s*(,\s*(?<second>[0-9]+)\s*)?\))?\z",
        RegexOptions.CultureInvariant
    );

    private DatabaseColumnType(string name, string modifiers)
    {
        Name = name;
        Modifiers = modifiers;
    }

    /// <summary>The name, with its schema, in lower case, which is what PostgreSQL reads of an unquoted name.</summary>
    public string Name { get; }

    /// <summary>The <c>(n)</c> or <c>(n,m)</c> after it, or empty.</summary>
    public string Modifiers { get; }

    /// <summary>
    /// Whether <c>force: true</c> took it outside of the table of types (079). It says nothing of the database, so two
    /// types that differ in it alone are one.
    /// </summary>
    public bool IsForced { get; init; }

    /// <summary>
    /// Whether the size of a type gave it (079), and no annotation. It says nothing of the database either.
    /// </summary>
    public bool IsOfSize { get; init; }

    /// <summary>The annotation that says it, as a declaration writes it.</summary>
    public string Annotation =>
        $"@postgres::column_type(\"{Sql}\"{(IsForced ? ", force: true" : string.Empty)})";

    /// <summary>The type as SQL writes it.</summary>
    public string Sql => Name + Modifiers;

    /// <summary>
    /// The type without its modifiers, for a cast that must not cut a value: an explicit cast to <c>varchar(n)</c> cuts a
    /// longer value without an error. <c>char</c> and <c>bit</c> alone mean a length of one, so they are written as the
    /// types that have none.
    /// </summary>
    public string Unlimited =>
        Name switch
        {
            "char" or "character" or "nchar" => "bpchar",
            "bit" => "varbit",
            _ => Name,
        };

    /// <summary>Whether it is <c>text</c> itself, which what reads text takes as it is.</summary>
    public bool IsText => Sql == "text";

    /// <summary>Whether it is a text of any length.</summary>
    public bool IsUnboundedText => Name is "text" or "varchar" && Modifiers.Length == 0;

    /// <summary>Whether it is a number of any size.</summary>
    public bool IsUnboundedNumber => Name is "numeric" or "decimal" && Modifiers.Length == 0;

    /// <summary>
    /// The characters that a column of it holds, or null for one of no length. <c>char</c> alone is one character.
    /// </summary>
    public int? Characters =>
        Name switch
        {
            "varchar" or "bpchar" => Length,
            "char" or "character" or "nchar" => Modifiers.Length == 0 ? 1 : Length,
            _ => null,
        };

    /// <summary>The <c>(p)</c> or <c>(p,s)</c> of a number; null for none, and for another type.</summary>
    public (int Precision, int Scale)? Digits
    {
        get
        {
            if (Name is not ("numeric" or "decimal") || Modifiers.Length <= 2)
            {
                return null;
            }

            var parts = Modifiers.Substring(1, Modifiers.Length - 2).Split(',');

            return
                int.TryParse(
                    parts[0],
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var precision
                )
                && int.TryParse(
                    parts.Length == 1 ? "0" : parts[1],
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var scale
                )
                ? (precision, scale)
                : null;
        }
    }

    /// <summary>Whether it is a string of characters, whose length counts them.</summary>
    public bool IsCharacters => Name is "varchar" or "char" or "character";

    /// <summary>The <c>n</c> of <c>(n)</c>; null for none or for <c>(n,m)</c>.</summary>
    public int? Length =>
        Modifiers.Length > 2
        && int.TryParse(
            Modifiers.Substring(1, Modifiers.Length - 2),
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out var length
        )
            ? length
            : null;

    /// <summary>The type written as <paramref name="text"/>, or null when it names none.</summary>
    public static DatabaseColumnType? From(string text)
    {
        var match = Grammar.Match(text);

        if (!match.Success)
        {
            return null;
        }

        var first = match.Groups["first"];
        var second = match.Groups["second"];

        var modifiers =
            !first.Success ? string.Empty
            : !second.Success ? $"({first.Value})"
            : $"({first.Value},{second.Value})";

        return new DatabaseColumnType(match.Groups["name"].Value.ToLowerInvariant(), modifiers);
    }

    public bool Equals(DatabaseColumnType other) =>
        Name == other.Name && Modifiers == other.Modifiers;

    public override int GetHashCode() => System.StringComparer.Ordinal.GetHashCode(Sql);

    public override string ToString() => Sql;
}
