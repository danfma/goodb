using System.Globalization;
using Goodb.Abstractions.Mapping;

namespace Goodb.Abstractions.Sessions;

/// <summary>
/// One session value as the text of a setting of the database, written so that the database reads the same value back
/// whatever its own locale. A text that the database would read as no value is refused.
/// </summary>
public readonly record struct SessionSetting
{
    private const string DateFormat = "yyyy-MM-dd";
    private const string TimeFormat = "HH:mm:ss.ffffff";
    private const string WallClockFormat = DateFormat + "'T'" + TimeFormat;

    private SessionSetting(string name, string value)
    {
        Name = name;
        Value = value;
    }

    /// <summary>The name of the setting.</summary>
    public string Name { get; }

    /// <summary>The value as text.</summary>
    public string Value { get; }

    /// <summary>The setting of a <c>string</c> value.</summary>
    public static SessionSetting Of(string name, string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentException.ThrowIfNullOrEmpty(value, name);

        return new SessionSetting(name, value);
    }

    /// <summary>The setting of a <c>char</c> value.</summary>
    public static SessionSetting Of(string name, char value)
    {
        if (value == '\0')
        {
            throw new ArgumentException("A session value cannot be the zero character.", name);
        }

        return Of(name, value.ToString());
    }

    /// <summary>The setting of a <c>bool</c> value.</summary>
    public static SessionSetting Of(string name, bool value) => Of(name, value ? "true" : "false");

    /// <summary>The setting of a <c>long</c> value.</summary>
    public static SessionSetting Of(string name, long value) =>
        Of(name, value.ToString(CultureInfo.InvariantCulture));

    /// <summary>The setting of a <c>float</c> value.</summary>
    public static SessionSetting Of(string name, float value) =>
        Of(name, value.ToString("R", CultureInfo.InvariantCulture));

    /// <summary>The setting of a <c>double</c> value.</summary>
    public static SessionSetting Of(string name, double value) =>
        Of(name, value.ToString("R", CultureInfo.InvariantCulture));

    /// <summary>The setting of a <c>decimal</c> value.</summary>
    public static SessionSetting Of(string name, decimal value) =>
        Of(name, value.ToString(CultureInfo.InvariantCulture));

    /// <summary>The setting of a <c>Guid</c> value.</summary>
    public static SessionSetting Of(string name, Guid value) => Of(name, value.ToString("D"));

    /// <summary>The setting of a <c>DateOnly</c> value.</summary>
    public static SessionSetting Of(string name, DateOnly value) =>
        Of(name, value.ToString(DateFormat, CultureInfo.InvariantCulture));

    /// <summary>The setting of a <c>TimeOnly</c> value.</summary>
    public static SessionSetting Of(string name, TimeOnly value) =>
        Of(name, value.ToString(TimeFormat, CultureInfo.InvariantCulture));

    /// <summary>A <c>DateTime</c> of the language, an instant.</summary>
    public static SessionSetting Instant(string name, DateTime value) =>
        Of(
            name,
            UtcInstant.From(value).Value.ToString(WallClockFormat, CultureInfo.InvariantCulture)
                + "Z"
        );

    /// <summary>A <c>LocalDateTime</c> of the language, a date and a time without a zone.</summary>
    public static SessionSetting LocalDateTime(string name, DateTime value) =>
        Of(
            name,
            WallClockDateTime
                .From(value)
                .Value.ToString(WallClockFormat, CultureInfo.InvariantCulture)
        );
}
