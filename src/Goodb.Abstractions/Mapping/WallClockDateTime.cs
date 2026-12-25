namespace Goodb.Abstractions.Mapping;

/// <summary>
/// What a GoodbQL <c>LocalDateTime</c> holds: a date and time as a clock on a wall shows it, without a zone,
/// to the microsecond. Its <see cref="DateTime"/> has <see cref="DateTimeKind.Unspecified"/>.
/// </summary>
public readonly record struct WallClockDateTime
{
    private WallClockDateTime(DateTime value) =>
        Value = new DateTime(StoredPrecision.Ticks(value), DateTimeKind.Unspecified);

    /// <summary>The date and time, with <see cref="DateTimeKind.Unspecified"/>.</summary>
    public DateTime Value { get; }

    /// <summary>The wall-clock time an application writes.</summary>
    /// <param name="value">A value without a kind.</param>
    /// <returns>The wall-clock time.</returns>
    /// <exception cref="ArgumentException">The value is UTC or local.</exception>
    public static WallClockDateTime From(DateTime value) =>
        value.Kind == DateTimeKind.Unspecified
            ? new WallClockDateTime(value)
            : throw new ArgumentException(
                $"The DateTime '{value:yyyy-MM-ddTHH:mm:ss.ffffff}' has Kind={value.Kind}, but a LocalDateTime is a "
                    + "wall-clock time without a zone, so storing it would drop what the value says. Convert it to the "
                    + "zone you mean, then use DateTime.SpecifyKind(value, DateTimeKind.Unspecified).",
                nameof(value)
            );

    /// <summary>As <see cref="From(DateTime)"/>, for a value that may be absent.</summary>
    /// <param name="value">A value without a kind, or null.</param>
    /// <returns>The wall-clock time, or null.</returns>
    public static WallClockDateTime? From(DateTime? value) =>
        value is { } present ? From(present) : null;

    /// <summary>As <see cref="From(DateTime)"/>, for every value of a list.</summary>
    /// <param name="values">Values without a kind.</param>
    /// <returns>The wall-clock times.</returns>
    public static IReadOnlyList<WallClockDateTime> From(IReadOnlyList<DateTime> values)
    {
        ArgumentNullException.ThrowIfNull(values);

        var wallClocks = new WallClockDateTime[values.Count];

        for (var i = 0; i < wallClocks.Length; i++)
        {
            wallClocks[i] = From(values[i]);
        }

        return wallClocks;
    }

    /// <summary>The wall-clock time a database holds, whatever kind the driver gave it.</summary>
    /// <param name="value">A value read by a driver.</param>
    /// <returns>The wall-clock time.</returns>
    public static WallClockDateTime FromStored(DateTime value) => new(value);

    /// <summary>As <see cref="FromStored(DateTime)"/>, for a value that may be absent.</summary>
    /// <param name="value">A value read by a driver, or null.</param>
    /// <returns>The wall-clock time, or null.</returns>
    public static WallClockDateTime? FromStored(DateTime? value) =>
        value is { } present ? FromStored(present) : null;

    /// <summary>The wall-clock time as a <see cref="DateTime"/>.</summary>
    /// <param name="self">The wall-clock time.</param>
    public static implicit operator DateTime(WallClockDateTime self) => self.Value;
}
