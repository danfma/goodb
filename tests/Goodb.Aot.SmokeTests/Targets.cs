using System;
using System.Collections.Generic;

namespace Goodb.Aot.SmokeTests;

// The types of the user that the queries of 046 name in 'into'.

public sealed class TypedItem(string Name, IReadOnlySet<TypedNote> Notes)
{
    public string Name { get; } = Name;

    public IReadOnlySet<TypedNote> Notes { get; } = Notes;
}

public readonly record struct TypedNote(Guid Id, string Text);

public sealed record TypedBasket(
    IReadOnlyList<TypedLine> Lines,
    IReadOnlyDictionary<string, TypedPrice> ByCode
);

public sealed record TypedLine(int Id, string Code);

public readonly record struct TypedPrice(decimal Price);

public sealed record TypedLoan(int Id, TypedLocker? Locker);

public sealed record TypedLocker(string Label);

// Feature 056: a query without 'from' returning a page and aggregates into user types.
public readonly record struct PaymentSummary(int Id, decimal Amount);

public sealed record PaymentPage(IReadOnlyList<PaymentSummary> Items, int Total, bool HasLarge);
