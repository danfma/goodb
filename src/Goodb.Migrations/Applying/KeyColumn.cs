namespace Goodb.Migrations.Applying;

/// <summary>
/// A column of the key of an index (063): what it is over, its direction, and where NULL stands. It becomes text only
/// in what is said of it, since a column may be called as such a text reads.
/// </summary>
internal readonly record struct KeyColumn
{
    private const string Unwritten = "(expression)";

    private KeyColumn(string? name, bool isDescending, bool? isNullsFirst)
    {
        Name = name;
        IsDescending = isDescending;
        IsNullsFirst = isNullsFirst;
    }

    /// <summary>The column, or null for an expression.</summary>
    public string? Name { get; }

    /// <summary>The expression as the database writes it (101), when it is one and that is known.</summary>
    public string? Expression { get; init; }

    /// <summary>
    /// The collation that the database orders it by: of an expression any, and of a column one that is not its own.
    /// </summary>
    public string? Collation { get; init; }

    public bool IsDescending { get; }

    /// <summary>Where NULL stands, when that is not where the direction puts it; else null.</summary>
    public bool? IsNullsFirst { get; }

    public static KeyColumn From(string name, bool isDescending, bool? isNullsFirst = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);

        return new KeyColumn(name, isDescending, isNullsFirst);
    }

    /// <summary>A part of a key that is computed, as the call of a function is (101).</summary>
    public static KeyColumn OfExpression(bool isDescending, bool? isNullsFirst = null) =>
        new(name: null, isDescending, isNullsFirst);

    /// <summary>
    /// Whether they are over one column, or both over an expression, in one order. What the expressions are is compared by
    /// who can ask the database (<see cref="IndexKeyComparison"/>).
    /// </summary>
    /// <param name="other">The column of the other side.</param>
    /// <param name="names">How the database compares names.</param>
    public bool IsSameAs(KeyColumn other, IEqualityComparer<string> names) =>
        names.Equals(Name, other.Name)
        && IsDescending == other.IsDescending
        && IsNullsFirst == other.IsNullsFirst;

    public override string ToString() =>
        (Name ?? Expression ?? Unwritten)
        + (IsDescending ? " desc" : "")
        + IsNullsFirst switch
        {
            true => " nulls first",
            false => " nulls last",
            null => "",
        };
}
