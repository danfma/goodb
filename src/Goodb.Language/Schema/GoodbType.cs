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

    public bool IsReal => Name is "Float" or "Double";

    public bool IsText => Name is "String" or "Char";

    public bool IsJson => Name is "Json" or "JsonText";

    /// <summary>Whether values are a run of bytes, which C# holds as a <c>byte[]</c> (054).</summary>
    public bool IsBinary => Name == "Bytes";

    /// <summary>Whether a value of the type can be written in GoodbQL. Bytes only come as a parameter.</summary>
    public bool HasLiteral => !IsBinary;

    /// <summary>Whether C# holds a value of the type by reference, so that an optional one has no <c>Value</c>.</summary>
    public bool IsHeldByReference => Name == "String" || IsJson || IsBinary;

    public bool IsTemporal => Name is "DateTime" or "LocalDateTime" or "Date" or "Time";

    /// <summary>Whether it is a collection of values, which is one column (037).</summary>
    public bool IsCollection => Name.EndsWith(">", System.StringComparison.Ordinal);

    /// <summary>Whether values of the type have an equality, so they can be filtered or unique.</summary>
    public bool IsComparable => Name != "JsonText" && !IsCollection;

    /// <summary>Whether values of the type can form groups in <c>group … by</c> or distinct counts (087).</summary>
    public bool CanGroup => !IsJson && !IsCollection;

    /// <summary>
    /// Whether values of the type can identify a row or its version. A whole document or collection cannot, nor can
    /// bytes, which C# compares by reference.
    /// </summary>
    public bool CanIdentify => !IsJson && !IsCollection && !IsBinary;

    /// <summary>Whether a value of the type costs little to read; a document, a collection or bytes may be of any size.</summary>
    public bool IsSmall => !IsJson && !IsCollection && !IsBinary;

    /// <summary>
    /// Whether values of the type have an order. PostgreSQL has one for <c>Json</c>, but it means nothing to a reader
    /// and differs from the text SQLite sorts by.
    /// </summary>
    public bool IsSortable => !IsJson && !IsCollection && !IsBinary;

    /// <summary>
    /// Whether a member of the type can order a <c>List</c> (030 FR-002): a query sorts by a <c>Bool</c>, but two
    /// values are no order to keep a list in.
    /// </summary>
    public bool CanOrderList => IsSortable && Name != "Bool";

    public static GoodbType Byte { get; } = new("Byte");

    public static GoodbType Char { get; } = new("Char");

    public static GoodbType Bool { get; } = new("Bool");

    public static GoodbType String { get; } = new("String");

    public static GoodbType Int { get; } = new("Int");

    public static GoodbType Long { get; } = new("Long");

    public static GoodbType Decimal { get; } = new("Decimal");

    public static GoodbType Double { get; } = new("Double");

    public static GoodbType DateTime { get; } = new("DateTime");

    public static GoodbType Date { get; } = new("Date");

    public static GoodbType LocalDateTime { get; } = new("LocalDateTime");

    /// <summary>What a duration is told to be (126). No value is of it, and no declaration names it.</summary>
    public static GoodbType Duration { get; } = new("Duration");

    public static GoodbType Json { get; } = new("Json");

    public static GoodbType JsonText { get; } = new("JsonText");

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

    /// <summary>
    /// Whether a value of this type can be compared with one of <paramref name="other"/>. As in C#, a <c>Decimal</c>
    /// is not compared with a <c>Float</c> or a <c>Double</c>.
    /// </summary>
    public bool IsCompatibleWith(GoodbType other) =>
        this == other
        || (IsNumeric && other.IsNumeric && Promoted(other) is not null)
        || (IsText && other.IsText);

    /// <summary>
    /// Whether one is an instant and the other a wall-clock time. Both are a <c>DateTime</c> in C#, so only the
    /// build can keep them apart.
    /// </summary>
    public bool MixesInstantWith(GoodbType other) => ValueComparison.Mixes(Name, other.Name);

    /// <summary>
    /// The type of arithmetic between two numbers, as in C#: at least an <c>Int</c>. Null for a <c>Decimal</c> with a
    /// <c>Float</c> or a <c>Double</c>, which C# does not combine without a cast.
    /// </summary>
    public GoodbType? Promoted(GoodbType other)
    {
        if (Name == "Decimal" || other.Name == "Decimal")
        {
            return IsReal || other.IsReal ? null : Decimal;
        }

        var wider = ComparedWith(other);

        return System.Array.IndexOf(Widening, wider.Name) < System.Array.IndexOf(Widening, "Int")
            ? Int
            : wider;
    }

    /// <summary>
    /// Whether a database has to be told how to compare a whole number of this type as a <paramref name="type"/>, to
    /// answer as C# does: always as a <c>Decimal</c>, and otherwise when <paramref name="type"/> cannot hold every
    /// value of this one.
    /// </summary>
    public bool NeedsConversionToCompareAs(GoodbType type) =>
        IsInteger
        && type.Name switch
        {
            "Decimal" => true,
            "Float" => Name is "Int" or "Long",
            "Double" => Name == "Long",
            _ => false,
        };

    /// <summary>Whether C# converts a value of this type to <paramref name="target"/> without a cast.</summary>
    public bool ConvertsTo(GoodbType target) =>
        this == target
        || (
            IsNumeric
            && target.IsNumeric
            && ComparedWith(target) == target
            && !(IsReal && target == Decimal)
        );

    /// <summary>The one of the two that C# converts the other to without a cast, or null where it converts neither.</summary>
    public GoodbType? WiderWith(GoodbType other) =>
        ConvertsTo(other) ? other
        : other.ConvertsTo(this) ? this
        : null;

    public static implicit operator string(GoodbType self) => self.Name;

    public override string ToString() => Name;
}
