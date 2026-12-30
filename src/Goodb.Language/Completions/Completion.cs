using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Completions;

/// <summary>What an item of a completion is.</summary>
internal enum CompletionKind
{
    Keyword,
    ValueType,
    Scalar,
    Record,
    Alias,
    Entity,
    Trait,
    Collection,
    Annotation,
    Option,
    Member,
    Reference,
    Method,
    Property,
    Function,
    Row,
    Let,
    Parameter,
    Binding,
    Body,
    SessionValue,
}

/// <summary>How likely an item is to be what is meant, which orders the items: the lower, the earlier.</summary>
internal enum CompletionRank
{
    Likely,
    Possible,
    Word,

    /// <summary>A word that is offered after every other item (094).</summary>
    LastWord,
}

/// <summary>One item that may be written where the cursor stands.</summary>
/// <param name="Label">The item as it is listed.</param>
/// <param name="Kind">What it is.</param>
internal sealed record Completion(string Label, CompletionKind Kind)
{
    /// <summary>Its type or signature.</summary>
    public string? Detail { get; init; }

    /// <summary>The comment above its declaration.</summary>
    public string? Documentation { get; init; }

    /// <summary>The value type that it gives, where that is known.</summary>
    public string? ValueType { get; init; }

    public CompletionRank Rank { get; init; } = CompletionRank.Possible;

    /// <summary>What is written in place of the word; the label where it is null.</summary>
    public string? Written { get; init; }

    /// <summary>What a client that takes snippets writes instead, with its stops.</summary>
    public string? Snippet { get; init; }

    public string Text => Written ?? Label;
}

/// <summary>The items at a place of a text.</summary>
/// <param name="Items">The items.</param>
/// <param name="Word">The word that an item replaces, which is empty where none is written.</param>
internal sealed record CompletionList(IReadOnlyList<Completion> Items, TextSpan Word);
