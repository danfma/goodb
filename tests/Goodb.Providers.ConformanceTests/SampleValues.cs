namespace Goodb.Providers.ConformanceTests;

/// <summary>One value for each GoodbQL value type; <see cref="Whole"/> tells the samples of a test apart.</summary>
internal sealed record SampleValues(
    string Text,
    char Letter,
    byte Tiny,
    short Small,
    int Whole,
    long Large,
    float Single,
    double Ratio,
    decimal Amount,
    bool Flag,
    Guid Code,
    DateTime Moment,
    DateOnly Day,
    TimeOnly Hour,
    string Document
)
{
    public static SampleValues Smallest { get; } =
        new(
            string.Empty,
            'a',
            byte.MinValue,
            short.MinValue,
            int.MinValue,
            long.MinValue,
            float.MinValue,
            double.MinValue,
            decimal.MinValue,
            false,
            Guid.Empty,
            new DateTime(1900, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            new DateOnly(1900, 1, 1),
            TimeOnly.MinValue,
            "null"
        );

    public static SampleValues Largest { get; } =
        new(
            "quote \" slash \\ comma , brace } line \n accent é emoji 😀",
            'é',
            byte.MaxValue,
            short.MaxValue,
            int.MaxValue,
            long.MaxValue,
            float.MaxValue,
            double.MaxValue,
            decimal.MaxValue,
            true,
            Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff"),
            new DateTime(2999, 12, 31, 23, 59, 59, DateTimeKind.Utc),
            new DateOnly(2999, 12, 31),
            new TimeOnly(23, 59, 59),
            """{"list": [1, 2, {"deep": "}"}]}"""
        );

    /// <summary>Values that a double, a millisecond clock or a trimmed literal would change.</summary>
    public static SampleValues Precise { get; } =
        new(
            "[1,2]",
            '"',
            7,
            -7,
            1,
            9007199254740993,
            1f / 3,
            1d / 3,
            0.1234567890123456789012345678m,
            true,
            Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e"),
            new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc).AddMicroseconds(123456),
            new DateOnly(2026, 2, 28),
            new TimeOnly(10, 11, 12).Add(TimeSpan.FromMicroseconds(654321)),
            """{"n": 12345678901234567890.123456789}"""
        );

    public static SampleValues Bare { get; } =
        new(
            "bare",
            'b',
            1,
            1,
            2,
            1,
            1.5f,
            2.5,
            1.10m,
            false,
            Guid.Parse("11111111-1111-1111-1111-111111111111"),
            new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc),
            new DateOnly(2026, 6, 15),
            new TimeOnly(12, 0),
            "{}"
        );
}
