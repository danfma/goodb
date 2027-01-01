namespace Goodb.SourceGeneration.Parsing;

/// <summary>A word that begins a declaration of a <c>.goql</c> file, and what tells it from a name there.</summary>
/// <param name="Text">The word.</param>
internal sealed record DeclarationWord(string Text)
{
    /// <summary>Whether it declares a unit, or the group of some.</summary>
    public bool IsOfUnits { get; init; }

    /// <summary>Whether it declares members in braces, which the <see cref="SchemaParser"/> alone reads.</summary>
    public bool HasMembers { get; init; }

    /// <summary>Whether it stays a name everywhere but before a name (035), also where a unit is broken.</summary>
    public bool NeedsName { get; init; }

    /// <summary>Whether only the top of a file has it.</summary>
    public bool IsOfTheFile { get; init; }

    /// <summary>Whether it is a word of before, by which nothing but the recovery from an error goes.</summary>
    public bool IsForRecovery { get; init; }
}
