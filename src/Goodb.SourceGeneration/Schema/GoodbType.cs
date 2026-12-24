namespace Goodb.SourceGeneration.Schema;

/// <summary>A GoodbQL value type, and what can be done with its values.</summary>
internal readonly record struct GoodbType
{
    // From the narrowest to the widest, among the types that compare with each other.
    private static readonly string[] Widening =
    [
        "Byte",
        "Short",
        "Int",
        "Long",
        "Float",
        "Double",
        "Decimal",
        "Char",
        "String",
    ];

    private GoodbType(string name) => Name = name;

    public string Name { get; }

    public bool IsInteger => Name is "Byte" or "Short" or "Int" or "Long";

    public bool IsNumeric => IsInteger || Name is "Float" or "Double" or "Decimal";

    public bool IsText => Name is "String" or "Char";

    public bool IsJson => Name is "Json" or "JsonText";

    public bool IsTemporal => Name is "DateTime" or "LocalDateTime" or "Date" or "Time";

    /// <summary>Whether values of the type have an equality, so they can be filtered or unique.</summary>
    public bool IsComparable => Name != "JsonText";

    /// <summary>Whether values of the type can identify a row or its version. A whole document cannot.</summary>
    public bool CanIdentify => !IsJson;

    /// <summary>
    /// Whether values of the type have an order. PostgreSQL has one for <c>Json</c>, but it means nothing to a reader
    /// and differs from the text SQLite sorts by.
    /// </summary>
    public bool IsSortable => !IsJson;

    public static GoodbType Bool { get; } = new("Bool");

    public static GoodbType String { get; } = new("String");

    public static GoodbType Int { get; } = new("Int");

    public static GoodbType Long { get; } = new("Long");

    public static GoodbType Decimal { get; } = new("Decimal");

    /// <summary>The type written as <paramref name="name"/>; an unknown name is reported where it is declared.</summary>
    public static GoodbType From(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new System.ArgumentException("A type needs a name.", nameof(name));
        }

        return new GoodbType(name);
    }

    /// <summary>
    /// The type a comparison between this type and a compatible <paramref name="other"/> is made in: the wider one,
    /// whichever side it is written on.
    /// </summary>
    public GoodbType ComparedWith(GoodbType other) =>
        System.Array.IndexOf(Widening, other.Name) > System.Array.IndexOf(Widening, Name)
            ? other
            : this;

    /// <summary>Whether a value of this type can be compared with one of <paramref name="other"/>.</summary>
    public bool IsCompatibleWith(GoodbType other) =>
        this == other || (IsNumeric && other.IsNumeric) || (IsText && other.IsText);

    /// <summary>
    /// Whether one is an instant and the other a wall-clock time. Both are a <c>DateTime</c> in C#, so only the
    /// build can keep them apart.
    /// </summary>
    public bool MixesInstantWith(GoodbType other) => ValueComparison.Mixes(Name, other.Name);

    public static implicit operator string(GoodbType self) => self.Name;

    public override string ToString() => Name;
}
