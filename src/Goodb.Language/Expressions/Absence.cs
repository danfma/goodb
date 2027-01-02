namespace Goodb.SourceGeneration.Expressions;

/// <summary>
/// Whether a value may not be there, and the parameter <c>name: Type?</c> of the unit that it can be missing because
/// of (052), if there is one. What an expression makes of values takes both from them at once.
/// </summary>
internal sealed record Absence
{
    private Absence(
        bool isPossible,
        string? parameter,
        bool isWritten = false,
        bool isShownNotToBe = false,
        bool isShownByFilter = false
    )
    {
        IsPossible = isPossible;
        Parameter = parameter;
        IsWritten = isWritten;
        IsShownNotToBe = isShownNotToBe;
        IsShownByFilter = isShownByFilter;
    }

    /// <summary>That of a value that is always there.</summary>
    public static Absence None { get; } = new(false, null);

    /// <summary>That of a value that a row may not have.</summary>
    public static Absence Possible { get; } = new(true, null);

    /// <summary>That of the word <c>null</c> in a branch of a <c>? :</c> (113).</summary>
    public static Absence Written { get; } = new(true, null, isWritten: true);

    /// <summary>That of a parameter that may be missing, where a condition has shown that it is there (#423).</summary>
    public static Absence Shown { get; } = new(false, null, isShownNotToBe: true);

    /// <summary>
    /// That of a value of an <c>update</c> that may be missing, where the <c>where</c> has shown that it is there (#472).
    /// </summary>
    public static Absence ShownByFilter { get; } =
        new(false, null, isShownNotToBe: true, isShownByFilter: true);

    /// <summary>Whether the value may be NULL.</summary>
    public bool IsPossible { get; }

    /// <summary>The parameter that leaves the expression without a value where it has none itself.</summary>
    public string? Parameter { get; }

    /// <summary>
    /// Whether a <c>null</c> that is written may be why, also one in the body of a function, which no tree of the unit shows.
    /// </summary>
    public bool IsWritten { get; }

    /// <summary>
    /// Whether the value could be missing but for what a condition has shown, so that a <c>??</c> after it is still taken.
    /// </summary>
    public bool IsShownNotToBe { get; }

    /// <summary>
    /// Whether it is the <c>where</c> of the statement that has shown it. What is computed of the value is then written as
    /// where it may be missing, so that the SQL is the same with that condition and without.
    /// </summary>
    public bool IsShownByFilter { get; }

    /// <summary>That of a value that a row may not have, where <paramref name="isPossible"/>.</summary>
    public static Absence If(bool isPossible) => isPossible ? Possible : None;

    /// <summary>That of a parameter that may be missing.</summary>
    public static Absence Of(string parameter) => new(true, parameter);

    /// <summary>That of what is made of two values and is there where both are.</summary>
    public static Absence operator |(Absence left, Absence right) =>
        new(
            left.IsPossible || right.IsPossible,
            left.Parameter ?? right.Parameter,
            left.IsWritten || right.IsWritten,
            left.IsShownNotToBe || right.IsShownNotToBe,
            left.IsShownByFilter || right.IsShownByFilter
        );
}
