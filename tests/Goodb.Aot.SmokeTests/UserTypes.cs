using System;
using Goodb.Abstractions.Mapping;

namespace Goodb.Aot.SmokeTests;

// The types of the user of 045.

public readonly record struct ParcelId
{
    private ParcelId(int value) => Value = value;

    public int Value { get; }

    public static ParcelId From(int value) => new(value);
}

public sealed class ParcelIdConverter : IDatabaseConverter<ParcelId, int>
{
    public static ParcelId FromDatabase(int value) => ParcelId.From(value);

    public static int ToDatabase(ParcelId value) => value.Value;
}

public readonly record struct ReceiptId
{
    private ReceiptId(long value) => Value = value;

    public long Value { get; }

    public static ReceiptId From(long value)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);

        return new ReceiptId(value);
    }
}

public sealed class ReceiptIdConverter : IDatabaseConverter<ReceiptId, long>
{
    public static ReceiptId FromDatabase(long value) => ReceiptId.From(value);

    public static long ToDatabase(ReceiptId value) => value.Value;
}

public sealed record Tracking(string Code) : IDatabaseConverter<Tracking, string>
{
    public static Tracking FromDatabase(string value) => new(value);

    public static string ToDatabase(Tracking value) => value.Code;
}

public enum Speed
{
    Slow,
    Fast,
}

public sealed class SpeedConverter : IDatabaseConverter<Speed, string>
{
    public static Speed FromDatabase(string value) =>
        value == "fast" ? Speed.Fast
        : value == "slow" ? Speed.Slow
        : throw new FormatException($"'{value}' is no speed.");

    public static string ToDatabase(Speed value) => value == Speed.Fast ? "fast" : "slow";
}
