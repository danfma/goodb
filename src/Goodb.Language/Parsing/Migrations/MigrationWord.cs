namespace Goodb.SourceGeneration.Parsing.Migrations;

/// <summary>A word that begins a statement of a <c>.goml</c> file, or a change of its <c>alter entity</c>.</summary>
/// <param name="Text">The word.</param>
internal sealed record MigrationWord(string Text)
{
    /// <summary>Whether it begins a statement.</summary>
    public bool IsStatement { get; init; }

    /// <summary>Whether it begins a change inside <c>alter entity { … }</c>.</summary>
    public bool IsChange { get; init; }

    /// <summary>Whether a <c>{</c> has to follow it.</summary>
    public bool OpensBlock { get; init; }

    /// <summary>Whether the annotations of what it declares may follow it.</summary>
    public bool TakesAnnotations { get; init; }

    /// <summary>Whether it is a statement by itself.</summary>
    public bool StandsAlone { get; init; }
}
