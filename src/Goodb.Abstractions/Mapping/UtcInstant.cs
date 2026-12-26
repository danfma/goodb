namespace Goodb.Abstractions.Mapping;

/// <summary>
/// What a GoodbQL <c>DateTime</c> holds: an instant, in UTC, to the microsecond (the precision of the least
/// precise database). Every provider writes and reads through it, so the same value means the same instant
/// on all of them.
/// </summary>
public readonly record struct UtcInstant
{
    private UtcInstant(DateTime utc) =>
        Value = new DateTime(StoredPrecision.Ticks(utc), DateTimeKind.Utc);

    /// <summary>The instant, with <see cref="DateTimeKind.Utc"/>.</summary>
    public DateTime Value { get; }

    /// <summary>The instant an application's value stands for; a local value is converted to UTC.</summary>
    /// <param name="value">A UTC or local value.</param>
    /// <returns>The instant.</returns>
    /// <exception cref="ArgumentException">The value is <see cref="DateTimeKind.Unspecified"/>.</exception>
    public static UtcInstant From(DateTime value) =>
        value.Kind != DateTimeKind.Unspecified
            ? new UtcInstant(value.ToUniversalTime())
            : throw new ArgumentException(
                $"The DateTime '{value:yyyy-MM-ddTHH:mm:ss.ffffff}' has Kind=Unspecified, so it does not say which instant it is. "
                    + "Use DateTime.SpecifyKind(value, DateTimeKind.Utc) if it is already UTC, or "
                    + "DateTime.SpecifyKind(value, DateTimeKind.Local) if it is the local time of this machine.",
                nameof(value)
            );

    /// <summary>The instant a database holds: it stores UTC, so a value without a kind is UTC.</summary>
    /// <param name="value">A value read by a driver.</param>
    /// <returns>The instant.</returns>
    public static UtcInstant FromStored(DateTime value) =>
        new(
            value.Kind == DateTimeKind.Unspecified
                ? DateTime.SpecifyKind(value, DateTimeKind.Utc)
                : value.ToUniversalTime()
        );

    /// <summary>
    /// The instants of a <c>Set</c> of values, once each: two values of one microsecond are one.
    /// </summary>
    /// <param name="values">UTC or local values.</param>
    /// <returns>The distinct instants, in the order first met.</returns>
    public static DateTime[] Distinct(IReadOnlyCollection<DateTime> values)
    {
        ArgumentNullException.ThrowIfNull(values);

        return [.. values.Select(x => From(x).Value).Distinct()];
    }

    /// <summary>The instant as a <see cref="DateTime"/>.</summary>
    /// <param name="self">The instant.</param>
    public static implicit operator DateTime(UtcInstant self) => self.Value;
}
