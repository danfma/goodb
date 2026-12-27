using System.Globalization;

namespace Goodb.UserTypes.Domain;

/// <summary>A class type: it compares by value, as the address of a member has to.</summary>
public sealed record Email
{
    private Email(string value) => Value = value;

    public string Value { get; }

    public static Email From(string value) =>
        value.Contains('@')
            ? new Email(value)
            : throw new FormatException($"'{value}' is no e-mail address.");

    public override string ToString() => Value;
}

public readonly record struct MemberId
{
    private MemberId(Guid value) => Value = value;

    public Guid Value { get; }

    public static MemberId From(Guid value) => new(value);
}

public readonly record struct TicketNumber
{
    private TicketNumber(int value) => Value = value;

    public int Value { get; }

    public static TicketNumber From(int value) => new(value);
}

public readonly record struct Priority
{
    private Priority(int value) => Value = value;

    public int Value { get; }

    public static Priority From(int value) => new(value);
}

public readonly record struct Visit
{
    private Visit(DateTime at) => At = at;

    public DateTime At { get; }

    public static Visit From(DateTime at) => new(at);
}

/// <summary>A value type over a text.</summary>
public readonly record struct Handle
{
    private Handle(string value) => Value = value;

    public string Value { get; }

    public static Handle From(string value) => new(value);
}

/// <summary>A class type over a <c>Uuid</c>.</summary>
public sealed record TokenId
{
    private TokenId(Guid value) => Value = value;

    public Guid Value { get; }

    public static TokenId From(Guid value) => new(value);
}

/// <summary>A class type over an instant.</summary>
public sealed record Deadline
{
    private Deadline(DateTime at) => At = at;

    public DateTime At { get; }

    public static Deadline From(DateTime at) => new(at);
}

public enum TicketState
{
    Open,
    Closed,
}

/// <summary>A key that the database fills: its text, <c>usr_42</c>, is not the number that is stored.</summary>
public readonly record struct UserId
{
    private const string Prefix = "usr_";

    private UserId(string text) => Text = text;

    public string Text { get; }

    public long Number => long.Parse(Text.AsSpan(Prefix.Length), CultureInfo.InvariantCulture);

    public override string ToString() => Text;

    public static UserId From(long number)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(number);

        return new UserId(string.Create(CultureInfo.InvariantCulture, $"{Prefix}{number}"));
    }
}
