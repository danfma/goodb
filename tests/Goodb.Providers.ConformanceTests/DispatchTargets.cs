namespace Goodb.Providers.ConformanceTests;

// The types of the user that the queries of 'dispatch' name in 'into' (046): records, a struct and a class.

public sealed record Parcel(
    string Code,
    Recipient Addressee,
    Referrer? Referrer,
    IReadOnlySet<ParcelLine> Lines,
    IReadOnlyList<ParcelStop> Stops,
    IReadOnlyList<ParcelRemark> Remarks,
    IReadOnlyDictionary<string, ParcelMark> Marks,
    IReadOnlySet<ParcelSlot> Slots
);

public sealed record Recipient(int Id, string Name, IReadOnlySet<string> Aliases);

public readonly record struct Referrer(int Id, string Name, IReadOnlySet<string> Aliases);

public readonly record struct ParcelLine(int Id, int Quantity);

public sealed record ParcelStop(int Id, int Position);

public sealed record ParcelRemark(string Text);

public sealed record ParcelMark(string Name);

/// <summary>A class, whose own equality is that of its reference: the set compares it by its key all the same.</summary>
public sealed class ParcelSlot(int Number, ParcelCrate Crate)
{
    public int Number { get; } = Number;

    public ParcelCrate Crate { get; } = Crate;
}

public sealed record ParcelCrate(int Id);

public sealed record ParcelSummary(
    string Code,
    IReadOnlyList<ParcelLine> Lines,
    IReadOnlyList<ParcelStop> Stops
);
