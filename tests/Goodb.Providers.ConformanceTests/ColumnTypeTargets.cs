namespace Goodb.Providers.ConformanceTests;

/// <summary>The types that <c>accounts_typed</c> fills, from columns of other types than their members (044, 046).</summary>
public sealed record AccountSheet(
    Guid Id,
    string Email,
    Guid? External,
    IReadOnlySet<NoteCard> Notes
);

public sealed record NoteCard(Guid Id, string Label, AccountCard Account);

public sealed record AccountCard(Guid Id, string Email);
