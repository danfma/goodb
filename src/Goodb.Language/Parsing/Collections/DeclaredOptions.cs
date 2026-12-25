namespace Goodb.SourceGeneration.Parsing.Collections;

/// <summary>What the options of one collection say.</summary>
/// <param name="Order">From <c>order:</c>.</param>
/// <param name="Index">From <c>index:</c>.</param>
/// <param name="Start">From <c>start:</c>.</param>
/// <param name="Key">From <c>key:</c>.</param>
/// <param name="Owner">From <c>owner:</c>.</param>
/// <param name="IsRefused">Whether something in the parentheses was refused, which may be what the collection needs.</param>
internal sealed record DeclaredOptions(
    CollectionOrder? Order = null,
    CollectionKey? Key = null,
    CollectionOwner? Owner = null,
    bool IsRefused = false,
    CollectionIndex? Index = null,
    CollectionStart? Start = null
);
