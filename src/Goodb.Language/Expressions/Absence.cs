namespace Goodb.SourceGeneration.Expressions;

/// <summary>
/// Whether a value may not be there, and the parameter <c>name: Type?</c> of the unit that it can be missing because
/// of (052), if there is one. What an expression makes of values takes both from them at once.
/// </summary>
internal sealed record Absence
{
    private Absence(bool isPossible, string? parameter)
    {
        IsPossible = isPossible;
        Parameter = parameter;
    }

    /// <summary>That of a value that is always there.</summary>
    public static Absence None { get; } = new(false, null);

    /// <summary>That of a value that a row may not have.</summary>
    public static Absence Possible { get; } = new(true, null);

    /// <summary>Whether the value may be NULL.</summary>
    public bool IsPossible { get; }

    /// <summary>The parameter that leaves the expression without a value where it has none itself.</summary>
    public string? Parameter { get; }

    /// <summary>That of a value that a row may not have, where <paramref name="isPossible"/>.</summary>
    public static Absence If(bool isPossible) => isPossible ? Possible : None;

    /// <summary>That of a parameter that may be missing.</summary>
    public static Absence Of(string parameter) => new(true, parameter);

    /// <summary>That of what is made of two values and is there where both are.</summary>
    public static Absence operator |(Absence left, Absence right) =>
        new(left.IsPossible || right.IsPossible, left.Parameter ?? right.Parameter);
}
